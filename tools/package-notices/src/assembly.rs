//! Read the CLI Assembly row and the assembly's file-version attribute.
//! The Unix SDK uses this attribute, even when a Win32 version resource exists.
use anyhow::{ensure, Context, Result};
use cildec::{read_compressed_u32, ErrorKind, Metadata, PeImage, Rid, TableId, Token};
use std::{fs, path::Path};

fn file_parts(text: &str) -> [u16; 4] {
    let mut parts = [0u16; 4];
    if text.split('.').count() > 4 {
        return parts;
    }
    for (part, field) in parts.iter_mut().zip(text.split('.')) {
        for digit in field.bytes() {
            if !digit.is_ascii_digit() {
                return parts;
            }
            *part = part.wrapping_mul(10).wrapping_add((digit - b'0').into());
        }
    }
    parts
}

// FileVersionInfo on Unix reads an optional string attribute, separately
// from the required Assembly definition. Preserve the last parsed value if
// the constructor or blob is unusable. A null SerString clears the version.
fn attribute(signature: &[u8], blob: &[u8]) -> Option<[u16; 4]> {
    let (&header, parameters) = signature.split_first()?;
    if header & 0x1f > 5 {
        return None;
    }
    let (arity, start) = read_compressed_u32(parameters).ok()?;
    if arity != 1 || !parameters[start..].starts_with(&[1, 0x0e]) {
        return None;
    }
    let data = blob.strip_prefix(&[1, 0])?;
    if data.first() == Some(&0xff) {
        return Some([0; 4]);
    }
    let (len, offset) = read_compressed_u32(data).ok()?;
    let text = data.get(offset..offset + len as usize)?;
    Some(file_parts(&String::from_utf8_lossy(text)))
}

fn file_version(metadata: &Metadata) -> Result<[u16; 4]> {
    let tables = metadata.tables();
    let mut version = [0; 4];
    for rid in tables.custom_attributes(Token::new(TableId::Assembly, 1))? {
        let attr = tables.custom_attribute(rid)?;
        let ctor = attr.constructor;
        let (namespace, name, signature) = match ctor.table() {
            Some(TableId::MemberRef) => {
                let member = tables.member_ref(ctor.rid())?;
                if member.class.table() != Some(TableId::TypeRef) {
                    continue;
                }
                let ty = tables.type_ref(member.class.rid())?;
                (ty.type_namespace, ty.type_name, member.signature)
            }
            Some(TableId::MethodDef) => {
                let owner = tables
                    .type_of_method(Rid::new(ctor.rid()))?
                    .context("Missing attribute owner")?;
                let ty = tables.type_def(owner.get())?;
                (
                    ty.type_namespace,
                    ty.type_name,
                    tables.method_def(ctor.rid())?.signature,
                )
            }
            _ => continue,
        };
        if metadata.strings().str(namespace)? != "System.Reflection"
            || metadata.strings().str(name)? != "AssemblyFileVersionAttribute"
        {
            continue;
        }

        if let Some(parts) = attribute(
            metadata.blobs().get(signature)?,
            metadata.blobs().get(attr.value)?,
        ) {
            version = parts;
        }
    }
    Ok(version)
}

const SMALL: &str = "Image is too small.";
const SECTIONS: &str = "Invalid number of sections declared in PE header.";
const OFFSET: &str = "Image is either too small or contains an invalid byte offset or count.";

// Preserve the SDK diagnostics for the DOS offset, PE signature and
// header-only COFF inputs when the managed image decoder rejects them.
fn image_error(bytes: &[u8]) -> &'static str {
    const ABSENT: &str = "PE image does not have metadata.";
    if bytes.is_empty() {
        return ABSENT;
    }
    if !bytes.starts_with(b"MZ") {
        if bytes.len() < 20 {
            return SMALL;
        }
        if !bytes.starts_with(&[0, 0, 255, 255]) && bytes[16..18] == [0, 0] {
            return ABSENT;
        }
        return "Unknown file format.";
    }
    if bytes.len() < 60 {
        return OFFSET;
    }
    let Some(raw) = bytes[60..].first_chunk::<4>() else {
        return SMALL;
    };
    let offset = u32::from_le_bytes(*raw) as usize;
    let Some(pe) = bytes.get(offset..) else {
        return OFFSET;
    };
    if pe.len() < 4 {
        return SMALL;
    }
    if !pe.starts_with(b"PE\0\0") {
        return "Invalid PE signature.";
    }
    if pe.len() < 24 {
        return SMALL;
    }
    // The COFF header specifies the size of the optional header and
    // the number of 40-byte section headers immediately following it.
    let sections = u16::from_le_bytes([pe[6], pe[7]]) as usize;
    let size = u16::from_le_bytes([pe[20], pe[21]]) as usize;
    if pe.len() < 24 + size {
        return SMALL;
    }
    if pe.len() < 24 + size + 40 * sections {
        return SECTIONS;
    }
    "Unknown file format."
}

// A truncated section table can be clamped by the decoder. Diagnose the
// table before the CLI lookup, and distinguish an empty read at EOF from
// an attempt to seek past EOF. Only called when decoding has failed.
fn cli_error(bytes: &[u8], image: &PeImage, error: cildec::Error) -> anyhow::Error {
    if image_error(bytes) == SECTIONS {
        return anyhow::anyhow!(SECTIONS);
    }
    match error.kind {
        ErrorKind::Truncated => anyhow::anyhow!(SMALL),
        ErrorKind::OutOfRange => {
            let rva = image.data_directory(cildec::pe::CLI_HEADER_DIRECTORY).rva;
            let at_end = image.sections().iter().any(|s| {
                s.contains_rva(rva)
                    && u64::from(s.pointer_to_raw_data) + u64::from(rva - s.virtual_address)
                        == bytes.len() as u64
            });
            anyhow::anyhow!(if at_end { SMALL } else { OFFSET })
        }
        _ => error.into(),
    }
}

fn metadata_error(error: cildec::Error) -> anyhow::Error {
    match error.kind {
        ErrorKind::Truncated | ErrorKind::OutOfRange => anyhow::anyhow!("Read out of bounds."),
        _ => anyhow::anyhow!("Invalid assembly metadata."),
    }
}

fn decode(bytes: &[u8]) -> Result<(String, String)> {
    let image = PeImage::parse(bytes).with_context(|| image_error(bytes))?;
    let directory = image
        .cli_header()
        .map_err(|error| cli_error(bytes, &image, error))?
        .metadata;
    let root = image
        .rva_slice(directory.rva, directory.size as usize)
        .context("Invalid metadata section span.")?;
    ensure!(root.starts_with(b"BSJB"), "Invalid COR20 header signature.");
    let metadata = Metadata::parse(root).map_err(metadata_error)?;
    let tables = metadata.tables();
    ensure!(
        tables.row_count(TableId::Assembly) == 1,
        "Expected one assembly definition."
    );
    let row = tables.assembly(1)?;
    ensure!(
        !metadata
            .strings()
            .str(row.name)
            .map_err(metadata_error)?
            .is_empty(),
        "Missing assembly name."
    );
    let assembly = format!(
        "{}.{}.{}.{}",
        row.major_version, row.minor_version, row.build_number, row.revision_number
    );
    // The SDK treats file-version discovery as best effort. PE, CLI and
    // Assembly validation above must still succeed.
    let [a, b, c, d] = file_version(&metadata).unwrap_or_default();
    Ok((assembly, format!("{a}.{b}.{c}.{d}")))
}

pub fn versions(path: &Path) -> Result<(String, String)> {
    decode(&fs::read(path)?)
}

#[test]
fn file_versions_follow_unix_sdk_component_rules() {
    assert_eq!(file_parts("5.0.25.56712"), [5, 0, 25, 56712]);
    assert_eq!(file_parts("1.65537.2a.3"), [1, 1, 2, 0]);
    assert_eq!(file_parts("1.2.3.4.5"), [0; 4]);
    assert_eq!(file_parts("4.2"), [4, 2, 0, 0]);
    assert_eq!(
        decode(b"MZ").unwrap_err().to_string(),
        "Image is either too small or contains an invalid byte offset or count."
    );
    assert_eq!(
        decode(&[0; 512]).unwrap_err().to_string(),
        "PE image does not have metadata."
    );
}

#[test]
fn file_version_is_optional_and_uses_lossy_utf8() {
    let sig = &[0x20, 1, 1, 0x0e];
    assert_eq!(attribute(sig, b"\x01\x00\x071.2.3.4"), Some([1, 2, 3, 4]));
    assert_eq!(attribute(sig, b"\x02\x00\x071.2.3.4"), None);
    assert_eq!(attribute(sig, b"\x01\x00\xff"), Some([0; 4]));
    assert_eq!(
        attribute(sig, b"\x01\x00\x071.0.0.\xff"),
        Some([1, 0, 0, 0])
    );
    assert_eq!(attribute(sig, b"\x01\x00\x111.0.0.0"), None);
    assert_eq!(attribute(&[0x20, 1, 1, 2], b"\x01\x00\x071.2.3.4"), None);
}

#[test]
fn truncation_reports_the_first_incomplete_image_region() {
    // Minimal PE32 headers with one section at RVA 0x2000. The CLI header
    // starts eight bytes into the section and points to a 64-byte metadata root.
    let mut image = vec![0u8; 656];
    image[..2].copy_from_slice(b"MZ");
    image[60] = 128;
    image[128..132].copy_from_slice(b"PE\0\0");
    image[134] = 1;
    image[148] = 224;
    image[152..154].copy_from_slice(&0x10bu16.to_le_bytes());
    image[244] = 16;
    image[360..364].copy_from_slice(&0x2008u32.to_le_bytes());
    image[364] = 72;
    image[384] = 144;
    image[388..392].copy_from_slice(&0x2000u32.to_le_bytes());
    image[392] = 144;
    image[396..400].copy_from_slice(&512u32.to_le_bytes());
    image[520] = 72;
    image[528..532].copy_from_slice(&0x2050u32.to_le_bytes());
    image[532] = 64;
    image[592..596].copy_from_slice(b"BSJB");
    image[604..608].copy_from_slice(&u32::MAX.to_le_bytes());
    for (length, expected) in [
        (152, SMALL),
        (376, SECTIONS),
        (512, OFFSET),
        (520, SMALL),
        (591, SMALL),
        (592, "Invalid metadata section span."),
        (624, "Invalid metadata section span."),
        (656, "Read out of bounds."),
    ] {
        assert_eq!(
            decode(&image[..length]).unwrap_err().to_string(),
            expected,
            "len={length}"
        );
    }
}
