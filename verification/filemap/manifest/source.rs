use super::{invalid, Result, Table, Value, ROOT};
use rustix::{
    fd::OwnedFd,
    fs::{open, openat, Mode, OFlags},
    io::Errno,
};
use std::{fs::File, io::Read, path::Path};

pub(super) fn fragment(name: &str) -> bool {
    name.strip_prefix("FILEMAP.")
        .and_then(|s| s.strip_suffix(".toml"))
        .is_some_and(|stem| {
            stem.split('.').all(|part| {
                part.as_bytes().first().is_some_and(u8::is_ascii_lowercase)
                    && part
                        .bytes()
                        .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit())
            })
        })
}

pub(super) fn files<'a>(raw: &'a Value, at: &str) -> Result<Vec<&'a Table>> {
    let tables = raw
        .as_array()
        .and_then(|a| a.iter().map(Value::as_table).collect::<Option<Vec<_>>>())
        .ok_or_else(|| invalid(at, "files must be an array containing only tables"))?;
    if tables.is_empty() {
        return Err(invalid(at, "files must contain at least one entry"));
    }
    Ok(tables)
}

// Resolve every sibling relative to the same directory handle. Neither a changed
// ancestor nor a final symlink may redirect a named document outside Meta.
fn document(root: &Path, parent: &OwnedFd, name: &str) -> Result<Table> {
    let relative = name
        .strip_prefix("Meta/")
        .ok_or_else(|| invalid(name, "expected a Meta document"))?;
    let path = root.join(name);
    let flags = OFlags::RDONLY | OFlags::NOFOLLOW | OFlags::CLOEXEC | OFlags::NONBLOCK;
    let unavailable = || invalid(name, "included file is unavailable in this snapshot");
    let denied = || format!("Access to the path '{}' is denied.", path.display());
    let regular = || invalid(name, "FILEMAP sources must be regular files");
    let fd = openat(parent, relative, flags, Mode::empty()).map_err(|e| match e {
        Errno::LOOP => regular(),
        _ if name != ROOT => unavailable(),
        Errno::NOENT => format!("Could not find file '{}'.", path.display()),
        Errno::ACCESS => denied(),
        _ => e.to_string(),
    })?;
    let mut reader = File::from(fd);
    let meta = reader.metadata().map_err(|e| e.to_string())?;
    if meta.is_dir() {
        return Err(if name == ROOT {
            denied()
        } else {
            unavailable()
        });
    }
    crate::lock_regular(&reader, meta.is_file()).map_err(|e| {
        if !meta.is_file() {
            regular()
        } else if name == ROOT {
            format!("{e} '{}'", path.display())
        } else {
            unavailable()
        }
    })?;
    let mut bytes = Vec::new();
    reader.read_to_end(&mut bytes).map_err(|e| {
        if name == ROOT {
            e.to_string()
        } else {
            unavailable()
        }
    })?;
    if bytes.starts_with(b"\xef\xbb\xbf") {
        return Err(invalid(name, "bytes contain a UTF-8 BOM"));
    }
    if !crate::policy::canonical_lines(&bytes) {
        return Err(invalid(
            name,
            "bytes must be strict UTF-8 without BOM/CR and end in LF",
        ));
    }
    let text =
        std::str::from_utf8(&bytes).map_err(|_| invalid(name, "bytes are not strict UTF-8"))?;
    super::syntax::parse(name, text)
}

pub(super) fn read(root: &Path) -> Result<Vec<(String, Table)>> {
    let meta = root.join("Meta");
    // Only look up named files. Reading the directory would require permission to list it.
    #[cfg(target_os = "linux")]
    let access = OFlags::PATH;
    #[cfg(target_os = "macos")]
    let access = OFlags::from_bits_retain(libc::O_SEARCH as _);
    #[cfg(not(any(target_os = "linux", target_os = "macos")))]
    let access = OFlags::RDONLY;
    let parent = open(
        &meta,
        OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC | access,
        Mode::empty(),
    )
    .map_err(|error| {
        if meta.is_symlink() {
            format!("non-regular repository entry {ROOT}: repository entry has a symlink ancestor")
        } else if error == Errno::ACCESS {
            format!(
                "Access to the path '{}' is denied.",
                root.join(ROOT).display()
            )
        } else if matches!(error, Errno::NOENT | Errno::NOTDIR) {
            format!(
                "Could not find a part of the path '{}'.",
                root.join(ROOT).display()
            )
        } else {
            error.to_string()
        }
    })?;
    let table = document(root, &parent, ROOT)?;
    let Some(version @ 2..=6) = table.get("schema_version").and_then(Value::as_integer) else {
        return Err(invalid(ROOT, "root schema_version must be 2, 3, 4, 5 or 6"));
    };
    let mut fragments = Vec::new();
    if let Some(include) = table.get("include") {
        const BAD_INCLUDE: &str = "include must be a nonempty array of FILEMAP.<scope>.toml names; scope segments use lowercase letters and digits, separated by dots";
        let names = include
            .as_array()
            .filter(|a| !a.is_empty())
            .and_then(|a| {
                a.iter()
                    .map(|v| v.as_str().filter(|s| fragment(s)))
                    .collect::<Option<Vec<_>>>()
            })
            .ok_or_else(|| invalid(ROOT, BAD_INCLUDE))?;
        if names.windows(2).any(|pair| pair[0] >= pair[1]) {
            return Err(invalid(
                ROOT,
                "include names must be unique and ordinally sorted",
            ));
        }
        for name in names {
            let path = format!("Meta/{name}");
            let fragment = document(root, &parent, &path)?;
            if fragment.len() != 2
                || !fragment.contains_key("files")
                || fragment.get("schema_version").and_then(Value::as_integer) != Some(version)
            {
                let message = format!(
                    "included files require exactly schema_version = {version} and nonempty files tables; \
                     nested include, resources, and residence_policy are not allowed"
                );
                return Err(invalid(&path, message));
            }
            files(&fragment["files"], &path)?;
            fragments.push((path, fragment));
        }
    }
    let mut documents = vec![(ROOT.into(), table)];
    documents.extend(fragments);
    Ok(documents)
}
