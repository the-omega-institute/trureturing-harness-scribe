//! Read the CLI Assembly row and the assembly's file-version attribute.
//! The Unix SDK uses this attribute, even when a Win32 version resource exists.
use anyhow::{bail, ensure, Context, Result};
use cildec::{read_compressed_u32, Metadata, PeImage, Rid, TableId, Token};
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

        // ECMA-335 II.23.2 and II.23.3: instance void .ctor(string),
        // little-endian prolog, then a length-prefixed UTF-8 SerString.
        ensure!(
            metadata.blobs().get(signature)? == [0x20, 1, 1, 0x0e],
            "Invalid file version signature."
        );
        let data = metadata
            .blobs()
            .get(attr.value)?
            .strip_prefix(&[1, 0])
            .context("Invalid file version prolog.")?;
        let (len, offset) = read_compressed_u32(data)?;
        let bytes = data
            .get(offset..offset + len as usize)
            .context("Truncated file version.")?;
        version = file_parts(std::str::from_utf8(bytes)?);
    }
    Ok(version)
}

fn decode(bytes: &[u8]) -> Result<(String, String)> {
    if bytes.len() < 64 {
        bail!("Image is too small.");
    }
    let image = PeImage::parse(bytes).context("Unknown file format.")?;
    let directory = image.cli_header()?.metadata;
    let root = image.rva_slice(directory.rva, directory.size as usize)?;
    ensure!(root.starts_with(b"BSJB"), "Invalid COR20 header signature.");
    let metadata = Metadata::parse(root).context("Invalid assembly metadata.")?;
    let tables = metadata.tables();
    ensure!(
        tables.row_count(TableId::Assembly) == 1,
        "Expected one assembly definition."
    );
    let row = tables.assembly(1)?;
    ensure!(
        !metadata.strings().str(row.name)?.is_empty(),
        "Missing assembly name."
    );
    let assembly = format!(
        "{}.{}.{}.{}",
        row.major_version, row.minor_version, row.build_number, row.revision_number
    );
    let [a, b, c, d] = file_version(&metadata)?;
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
        "Image is too small."
    );
    assert!(decode(&[0; 512]).is_err());
}
