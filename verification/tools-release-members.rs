#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

mod affected;
mod bytes;
mod closure;
mod definitions;
mod frozen;
mod lean_paths;
mod lean_project;
mod modules;
mod projection;
mod release_paths;
mod tools_pin;

type Digest = (u128, u128);

// Both archives contain the same 143 planning paths, modes and hashes
// authenticated by the host registrations for the installed #459 runtime.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn handoff() -> (Digest, Digest, Digest) {
    (
        (
            0x32cee32bc4dee184f0689b655e49ff79,
            0x7a061f2fa03afe19be24089e07134007,
        ),
        (
            0x1497b32181b44a7ac9adbee9cd7c48a0,
            0xa6f8161c8ab09e449d594fe5b95a82db,
        ),
        (
            0xb540ecf5bbf399eaea027126156a73d2,
            0xc56ac4fccfd7654c16e855a8e379c2ae,
        ),
    )
}

// Each authenticated module contributes two bytes, in order: whether its path
// changed and whether the effective snapshot contains that same path.
#[cfg(verus_keep_ghost)]
verus! {
    spec fn all_members(facts: &[u8], count: usize) -> bool {
        facts.len() == 2 * count
            && forall|i: int| 0 <= i < count ==>
                #[trigger] facts@[2 * i] == 1 && facts@[2 * i + 1] == 1
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures ok == all_members(facts, count)))]
fn covered(facts: &[u8], count: usize) -> bool {
    if count > usize::MAX / 2 || facts.len() != 2 * count {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= count, facts.len() == 2 * count,
            forall|j: int| 0 <= j < i ==>
                #[trigger] facts@[2 * j] == 1 && facts@[2 * j + 1] == 1,
        decreases count - i,
    ))]
    while i < count {
        if facts[2 * i] != 1 || facts[2 * i + 1] != 1 {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == ((archive == expected.0 || archive == expected.1) && registration == expected.2
        && no_overlay && count == 143 && all_members(facts, count)),
))]
fn unchanged(
    expected: (Digest, Digest, Digest),
    archive: Digest,
    registration: Digest,
    no_overlay: bool,
    facts: &[u8],
    count: usize,
) -> bool {
    let (previous, scoped, profile) = expected;
    ((archive.0 == previous.0 && archive.1 == previous.1)
        || (archive.0 == scoped.0 && archive.1 == scoped.1))
        && registration.0 == profile.0
        && registration.1 == profile.1
        && no_overlay
        && count == 143
        && covered(facts, count)
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (!current_has_tools && base == indexed && declared > 0 && declared == observed),
))]
fn eligible(
    base: Digest,
    indexed: Digest,
    current_has_tools: bool,
    declared: usize,
    observed: usize,
) -> bool {
    !current_has_tools
        && base.0 == indexed.0
        && base.1 == indexed.1
        && declared > 0
        && declared == observed
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn digest(value: &str) -> Result<Digest, &'static str> {
    if value.len() != 64
        || !value
            .bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
    {
        return Err("invalid tools release SHA-256");
    }
    let parse = |half| u128::from_str_radix(half, 16).map_err(|_| "invalid tools release SHA-256");
    Ok((parse(&value[..32])?, parse(&value[32..])?))
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn select(
    index: &str,
    base: Digest,
    current_has_tools: bool,
) -> Result<Option<Vec<&str>>, &'static str> {
    use std::collections::HashSet;

    if index.is_empty() {
        return Err("empty tools release inventory");
    }
    let mut selected = None;
    let mut releases = HashSet::new();
    for release in index.split_terminator("\n\n") {
        let mut lines = release.lines();
        let (hash, count) = lines
            .next()
            .and_then(|line| line.split_once('\t'))
            .ok_or("invalid tools release inventory header")?;
        let indexed = digest(hash)?;
        if !releases.insert(indexed) {
            return Err("duplicate tools release inventory");
        }
        let declared = count
            .parse::<usize>()
            .map_err(|_| "invalid tools release inventory count")?;
        let paths: Vec<_> = lines.collect();
        let distinct: HashSet<_> = paths.iter().copied().collect();
        if declared == 0
            || declared != paths.len()
            || distinct.len() != paths.len()
            || paths.iter().any(|path| {
                !path.starts_with("tools/")
                    || path.contains(['\\', '\0', '\r'])
                    || path
                        .split('/')
                        .any(|segment| matches!(segment, "" | "." | ".."))
            })
        {
            return Err("invalid tools release inventory members");
        }
        if eligible(base, indexed, current_has_tools, declared, paths.len()) {
            selected = Some(paths);
        }
    }
    Ok(selected)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn read_coverage(input: impl std::io::Read) -> std::io::Result<Vec<u8>> {
    use std::io::Read;
    // One extra byte distinguishes a complete frame from a longer input.
    let mut facts = Vec::new();
    input.take(2 * 143 + 1).read_to_end(&mut facts)?;
    Ok(facts)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn read_pin(input: &[u8]) -> Option<Vec<u8>> {
    tools_pin::read(std::str::from_utf8(input).ok()?)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn path_reply(
    mut input: impl std::io::Read,
    affected_base: Option<bool>,
) -> Result<Vec<u8>, String> {
    use release_paths::Route;
    use std::io::Read;
    let mut header = [0; 4];
    input.read_exact(&mut header).map_err(|e| e.to_string())?;
    let length = u64::from(u32::from_le_bytes(header)) * 2;
    let mut bytes = Vec::new();
    input
        .take(length + 1)
        .read_to_end(&mut bytes)
        .map_err(|e| e.to_string())?;
    if bytes.len() as u64 != length {
        return Err("invalid path manifest length".into());
    }
    let units: Vec<_> = bytes
        .chunks_exact(2)
        .map(|pair| u16::from_le_bytes([pair[0], pair[1]]))
        .collect();
    let (paths, route) = match affected_base {
        None => (lean_paths::select(&units), None),
        Some(base) => {
            let (paths, route) = release_paths::affected(&units, base);
            (paths, Some(route))
        }
    };
    let mut reply = Vec::with_capacity(5 + 8 * paths.len());
    match &route {
        None => (),
        Some(Route::Direct) => reply.push(0),
        Some(Route::MissingBase) => return Ok(vec![1]),
        Some(Route::Expand { .. }) => reply.push(2),
    }
    reply.extend_from_slice(&(paths.len() as u32).to_le_bytes());
    for path in paths {
        reply.extend_from_slice(&(path.start as u32).to_le_bytes());
        reply.extend_from_slice(&(path.end as u32).to_le_bytes());
    }
    if let Some(Route::Expand { retained, pin }) = route {
        reply.extend_from_slice(&(pin as u32).to_le_bytes());
        reply.extend_from_slice(&(retained.len() as u32).to_le_bytes());
        for index in retained {
            reply.extend_from_slice(&(index as u32).to_le_bytes());
        }
    }
    Ok(reply)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn word(input: &mut &[u8]) -> Result<usize, &'static str> {
    let (raw, rest) = input
        .split_first_chunk::<4>()
        .ok_or("missing request field")?;
    *input = rest;
    Ok(u32::from_le_bytes(*raw) as usize)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn path_field<'a>(input: &mut &'a [u8]) -> Result<&'a [u8], &'static str> {
    let path = text_field(input)?;
    if path.contains(&0) {
        return Err("invalid path bytes");
    }
    Ok(path)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn text_field<'a>(input: &mut &'a [u8]) -> Result<&'a [u8], &'static str> {
    let len = word(input)?;
    let bytes = input.split_off(..len).ok_or("missing text bytes")?;
    if bytes.is_empty() || std::str::from_utf8(bytes).is_err() {
        return Err("invalid text bytes");
    }
    Ok(bytes)
}

// The host reads snapshot or filesystem entries only on request. A projection
// supplies literal source_path values, not entries in a change manifest.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn definition_requests(mut input: &[u8], mode: &str) -> Result<Vec<u8>, &'static str> {
    fn field(out: &mut Vec<u8>, value: &[u8]) -> Result<(), &'static str> {
        let len = u32::try_from(value.len()).map_err(|_| "oversize definition path")?;
        out.extend_from_slice(&len.to_le_bytes());
        out.extend_from_slice(value);
        Ok(())
    }
    if !matches!(mode, "pairs" | "changes" | "projection") {
        return Err("unknown definition request");
    }
    let count = word(&mut input)?;
    let mut seen = std::collections::HashSet::new();
    let mut output = Vec::new();
    for _ in 0..count {
        let size = word(&mut input)?;
        let raw = input.split_off(..size).ok_or("missing definition path")?;
        let text = std::str::from_utf8(raw).map_err(|_| "invalid definition path")?;
        if mode == "pairs" {
            if let Some(md) = definitions::markdown(raw) {
                if !definitions::unaliased(raw) {
                    return Err("invalid Blueprint path");
                }
                output.push(3);
                field(&mut output, &md)?;
                field(
                    &mut output,
                    &definitions::definition(raw, true).ok_or("missing pair")?,
                )?;
            } else {
                output.push(0);
            }
            continue;
        }
        let normalized = text.replace('\\', "/");
        let path = if mode == "projection" {
            normalized.as_str()
        } else {
            let value = normalized.trim();
            let path = value.strip_prefix("./").unwrap_or(value);
            if !seen.insert(path.to_string()) {
                output.push(0);
                continue;
            }
            path
        };
        let path = path.as_bytes();
        let role = definitions::role(path);
        if role != 0 && !definitions::unaliased(path) {
            return Err("invalid definition path component");
        }
        if mode == "projection" && role != 2 {
            output.push(0);
        } else if role == 3 {
            output.push(2);
            field(&mut output, path)?;
        } else if let Some(definition) = definitions::definition(path, false) {
            output.push(1);
            field(&mut output, &definition)?;
        } else {
            output.push(0);
        }
    }
    if !input.is_empty() {
        return Err("trailing definition request");
    }
    Ok(output)
}

// Pair validation returns the first unmatched Markdown row or the row count.
// Selection returns indices of present files in distinct UTF-16 ordinal order.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn definition_facts(mut input: &[u8], guard: bool) -> Result<Vec<u8>, &'static str> {
    let count = word(&mut input)?;
    let mut first = count;
    let mut selected = std::collections::BTreeMap::new();
    for index in 0..count {
        let (&flags, tail) = input.split_first().ok_or("missing definition facts")?;
        input = tail;
        if flags > if guard { 3 } else { 1 } {
            return Err("invalid definition facts");
        }
        let action = definitions::select(flags & 1 != 0, flags & 2 != 0, guard);
        if guard {
            if action == 2 && first == count {
                first = index;
            }
        } else {
            let path = path_field(&mut input)?;
            if definitions::role(path) != 1 {
                return Err("expected a definition");
            }
            if action == 1 {
                let name = std::str::from_utf8(path).map_err(|_| "invalid definition")?;
                selected
                    .entry(name.encode_utf16().collect::<Vec<_>>())
                    .or_insert(index);
            }
        }
    }
    if !input.is_empty() {
        return Err("trailing definition facts");
    }
    let mut out = ((if guard { first } else { selected.len() }) as u32)
        .to_le_bytes()
        .to_vec();
    for index in selected.into_values() {
        out.extend_from_slice(&(index as u32).to_le_bytes());
    }
    Ok(out)
}

// The two lists refer to the same snapshot. A path dropped from the index
// can still change the set of bodies required by the remaining sources.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn read_bodies(mut input: &[u8], mode: &str) -> Result<Vec<u8>, &'static str> {
    let (check, archive) = match mode {
        "check" => (true, false),
        "current" => (false, false),
        "archive" => (false, true),
        _ => return Err("unknown snapshot mode"),
    };
    let n = word(&mut input)?;
    let paths = word(&mut input)?;
    if check && n != 0 {
        return Err("scoped content checks take no change list");
    }
    let mut changes = std::collections::HashSet::new();
    let mut imports = false;
    for _ in 0..n {
        let path = path_field(&mut input)?;
        if !changes.insert(path) {
            return Err("duplicate change path");
        }
        imports |= modules::classify(path) != 0;
    }
    let mut reply = Vec::new();
    for _ in 0..paths {
        let path = path_field(&mut input)?;
        let selected = modules::body(path, check, imports, archive, changes.contains(path));
        reply.push(u8::from(selected));
    }
    if !input.is_empty() {
        return Err("trailing snapshot data");
    }
    Ok(reply)
}

// Keep row order for callers indexing deleted paths, mirror owners and
// additional modules from the authenticated Inspector installation.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn module_rows(mut input: &[u8]) -> Result<Vec<u8>, &'static str> {
    let mut reply = Vec::new();
    for _ in 0..word(&mut input)? {
        let path = path_field(&mut input)?;
        reply.push(modules::classify(path));
        if let Some(name) = modules::module(path) {
            reply.extend_from_slice(&(name.len() as u32).to_le_bytes());
            reply.extend_from_slice(&name);
        }
    }
    if !input.is_empty() {
        return Err("trailing module data");
    }
    Ok(reply)
}

// Raw bytes are opaque, including a present empty file. Only changed pairs
// go through the canonical decoder before we receive their inventories.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn frozen_file<'a>(input: &mut &'a [u8]) -> Result<Option<&'a [u8]>, &'static str> {
    let len = word(input)?;
    if len == u32::MAX as usize {
        return Ok(None);
    }
    input
        .split_off(..len)
        .map(Some)
        .ok_or("incomplete frozen file")
}

type Declarations<'a> = Vec<(&'a [u8], &'a [u8])>;

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn declarations<'a>(input: &mut &'a [u8]) -> Result<Declarations<'a>, &'static str> {
    let mut entries = Vec::new();
    for _ in 0..word(input)? {
        entries.push((text_field(input)?, text_field(input)?));
    }
    Ok(entries)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn frozen_reply(mut input: &[u8], operation: &str) -> Result<Vec<u8>, &'static str> {
    let mut reply = Vec::new();
    for _ in 0..word(&mut input)? {
        let selected = match operation {
            "lean-frozen-files" => {
                let previous = frozen_file(&mut input)?;
                let current = frozen_file(&mut input)?;
                frozen::needs_records(previous, current)
            }
            "lean-frozen-records" => {
                let before = text_field(&mut input)?;
                let left = declarations(&mut input)?;
                let after = text_field(&mut input)?;
                let right = declarations(&mut input)?;
                frozen::owner_only(before, after, &left, &right)
            }
            _ => return Err("unknown frozen operation"),
        };
        reply.push(u8::from(selected));
    }
    if !input.is_empty() {
        return Err("trailing frozen input");
    }
    Ok(reply)
}

// Compare exact registration keys, including entries for deleted glob members.
// Build observations for the complete request before accepting any trigger.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn projection_reply(mut input: &[u8]) -> Result<u8, &'static str> {
    let registry_size = word(&mut input)?;
    let change_count = word(&mut input)?;
    let mut registered = std::collections::HashSet::new();
    for _ in 0..registry_size {
        if !registered.insert(path_field(&mut input)?) {
            return Err("duplicate projection input");
        }
    }
    let mut changes = Vec::new();
    for _ in 0..change_count {
        let path = path_field(&mut input)?;
        changes.push((path, registered.contains(path)));
    }
    if !input.is_empty() {
        return Err("trailing projection data");
    }
    Ok(u8::from(projection::required(&changes)))
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn write_reply(mut output: impl std::io::Write, bytes: &[u8]) -> std::io::Result<()> {
    // A binary reply may never trigger stdout's line-buffered write.
    output.write_all(bytes)?;
    output.flush()
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn report_error(mut diagnostics: impl std::io::Write, error: &str) {
    // Losing stderr must not turn a transport failure into a panic.
    let _ = writeln!(diagnostics, "{error}");
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn run() -> Result<bool, String> {
    use std::io::{self, Read, Write};

    let args: Vec<_> = std::env::args().skip(1).collect();
    if matches!(
        args.first().map(String::as_str),
        Some(
            "lean-consumers"
                | "lean-projection"
                | "lean-frozen-files"
                | "lean-frozen-records"
                | "lean-modules"
                | "lean-bodies"
                | "lean-definitions"
        )
    ) {
        let mut input = Vec::new();
        io::stdin()
            .read_to_end(&mut input)
            .map_err(|e| e.to_string())?;
        let reply = match args.as_slice() {
            [name] if name == "lean-projection" => vec![projection_reply(&input)?],
            [name] if name == "lean-consumers" => affected::plan(&input)?,
            [name, mode] if name == "lean-definitions" => match mode.as_str() {
                "guard" => definition_facts(&input, true)?,
                "present" => definition_facts(&input, false)?,
                _ => definition_requests(&input, mode)?,
            },
            [name] if name == "lean-modules" => module_rows(&input)?,
            [name, mode] if name == "lean-bodies" => read_bodies(&input, mode)?,
            [name] if matches!(name.as_str(), "lean-frozen-files" | "lean-frozen-records") => {
                frozen_reply(&input, name)?
            }
            _ => return Err("invalid module request".into()),
        };
        write_reply(io::stdout().lock(), &reply).map_err(|e| e.to_string())?;
        return Ok(true);
    }
    if matches!(
        args.first().map(String::as_str),
        Some("lean-paths" | "lean-affected")
    ) {
        let base = match args.as_slice() {
            [name] if name == "lean-paths" => None,
            [name, value] if name == "lean-affected" && value == "base" => Some(true),
            [name, value] if name == "lean-affected" && value == "no-base" => Some(false),
            _ => return Err("invalid Lean path arguments".into()),
        };
        let reply = path_reply(io::stdin().lock(), base)?;
        write_reply(io::stdout().lock(), &reply).map_err(|e| e.to_string())?;
        return Ok(true);
    }
    if let [mode, length] = args.as_slice() {
        if mode == "pin" {
            let size = length.parse::<u32>().map_err(|_| "invalid pin length")?;
            // An empty BoundedProcessRunner request inherits stdin. Never read it.
            let mut input = Vec::new();
            if size != 0 {
                io::stdin()
                    .take(u64::from(size) + 1)
                    .read_to_end(&mut input)
                    .map_err(|e| e.to_string())?;
            }
            if input.len() != size as usize {
                return Err("invalid pin length".into());
            }
            let Some(bytes) = read_pin(&input) else {
                return Ok(false);
            };
            write_reply(io::stdout().lock(), &bytes).map_err(|e| e.to_string())?;
            return Ok(true);
        }
    }
    if matches!(args.as_slice(), [name] if matches!(name.as_str(), "lean-origin" | "lean-digest" | "scribe-input")) {
        let mut input = Vec::new();
        io::stdin()
            .read_to_end(&mut input)
            .map_err(|e| e.to_string())?;
        return Ok(lean_project::check(&args[0], &input)?);
    }
    if let [mode, base, registration, count] = args.as_slice() {
        if mode != "unchanged" {
            return Err("invalid inventory operation".into());
        }
        let base = digest(base)?;
        let registration = digest(registration)?;
        let count = count.parse().map_err(|_| "invalid module count")?;
        let facts = read_coverage(io::stdin()).map_err(|e| e.to_string())?;
        // Ignored files and dangling links do not show up in git ls-files.
        let absent = |path: &str| {
            std::fs::symlink_metadata(path)
                .is_err_and(|error| error.kind() == io::ErrorKind::NotFound)
        };
        return Ok(unchanged(
            handoff(),
            base,
            registration,
            absent("tools") && absent("Meta/tools-release.json"),
            &facts,
            count,
        ));
    }
    let [base, current] = args.as_slice() else {
        return Err("usage: tools-release-members BASE_SHA256 empty|present".into());
    };
    let current_has_tools = match current.as_str() {
        "empty" => false,
        "present" => true,
        _ => return Err("invalid current tools observation".into()),
    };
    let index = include_str!("tools-release-members.tsv");
    let Some(paths) = select(index, digest(base)?, current_has_tools)? else {
        return Ok(false);
    };
    let mut output = io::BufWriter::new(io::stdout().lock());
    for path in paths {
        writeln!(output, "{path}").map_err(|error| error.to_string())?;
    }
    output.flush().map_err(|error| error.to_string())?;
    Ok(true)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn main() {
    match run() {
        Ok(true) => (),
        Ok(false) => std::process::exit(1),
        Err(error) => {
            report_error(std::io::stderr().lock(), &error);
            std::process::exit(2);
        }
    }
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::*;

    #[test]
    fn definition_roles_have_distinct_normalization_and_framing() {
        fn frame(paths: &[&str]) -> Vec<u8> {
            let mut bytes = (paths.len() as u32).to_le_bytes().to_vec();
            for path in paths {
                bytes.extend_from_slice(&(path.len() as u32).to_le_bytes());
                bytes.extend_from_slice(path.as_bytes());
            }
            bytes
        }
        let changes = frame(&[
            "  ./D5\\𝄞.lean\u{85}",
            "D5/𝄞.lean",
            "././D5/A.lean",
            "Blueprint/A.md",
            "",
        ]);
        let mut want = vec![1];
        want.extend_from_slice(&frame(&["Blueprint/D5/𝄞.scribe.cs"])[4..]);
        want.extend([0, 0, 0, 0]);
        assert_eq!(definition_requests(&changes, "changes").unwrap(), want);
        let records = frame(&[
            "./D5/A.lean",
            "D5\\𝄞.lean",
            "Blueprint/A.scribe.cs",
            "D5/A.lean ",
        ]);
        let mut expected = vec![0];
        expected.extend_from_slice(&want[..want.len() - 2]);
        assert_eq!(
            definition_requests(&records, "projection").unwrap(),
            expected
        );
        for path in [
            "D5//A.lean",
            "D5/./A.lean",
            "D5/../A.lean",
            "D5/\0/A.lean",
            r"D5\.\A.lean",
        ] {
            for mode in ["projection", "changes"] {
                assert!(definition_requests(&frame(&["D5/A.lean", path]), mode).is_err());
            }
        }
        assert!(definition_requests(&frame(&["Blueprint/D5//A.md"]), "pairs").is_err());
        for path in ["D5/.valid/A.lean", "D5/.../A.lean", "D5/A.B.lean"] {
            assert_eq!(
                definition_requests(&frame(&[path]), "projection").unwrap()[0],
                1
            );
        }
        let paths = frame(&[
            "Blueprint/A.md",
            "./Blueprint/A.md",
            "Blueprint/A.scribe.cs",
        ]);
        let mut pair = vec![3];
        pair.extend_from_slice(&frame(&["Blueprint/A.md", "Blueprint/A.scribe.cs"])[4..]);
        let mut both = pair.clone();
        both.push(0);
        both.extend(pair);
        assert_eq!(definition_requests(&paths, "pairs").unwrap(), both);
        for i in 0..paths.len() {
            assert!(definition_requests(&paths[..i], "pairs").is_err());
        }
        assert!(definition_requests(&[&paths[..], &[0]].concat(), "pairs").is_err());
        assert!(definition_requests(&paths, "unknown").is_err());
    }

    #[test]
    fn definition_observations_preserve_first_error_and_ordinal_membership() {
        assert_eq!(
            definition_facts(&[4, 0, 0, 0, 3, 0, 2, 2], true).unwrap(),
            2u32.to_le_bytes()
        );
        assert!(definition_facts(&[2, 0, 0, 0, 2, 4], true).is_err());
        let mut facts = 4u32.to_le_bytes().to_vec();
        for (exists, label) in [(1, "\u{e000}"), (0, "ABC"), (1, "𐀀"), (1, "𐀀")] {
            let path = format!("Blueprint/{label}.scribe.cs");
            facts.push(exists);
            facts.extend((path.len() as u32).to_le_bytes());
            facts.extend(path.as_bytes());
        }
        assert_eq!(
            definition_facts(&facts, false).unwrap(),
            [2, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0]
        );
        facts.push(0);
        assert!(definition_facts(&facts, false).is_err());
        assert!(definition_facts(&[1, 0, 0, 0, 2], false).is_err());
    }

    #[test]
    fn snapshot_selection_binds_changes_to_the_current_inventory() {
        fn request(changes: &[&str]) -> Vec<u8> {
            let paths = [
                "D5/Live.lean",
                "Golden/Frozen/state/M.lean.json",
                ".config/mise/conf.d/compiled-judge-runtime.toml",
                "Meta/extra",
                "Golden/Projection/a",
                "lean-report-inputs.json",
                "src/util.lean",
                "D5/README.md",
            ];
            let mut data = (changes.len() as u32).to_le_bytes().to_vec();
            data.extend_from_slice(&(paths.len() as u32).to_le_bytes());
            for p in changes.iter().chain(&paths) {
                data.extend_from_slice(&(p.len() as u32).to_le_bytes());
                data.extend_from_slice(p.as_bytes());
            }
            data
        }
        let empty = request(&[]);
        assert_eq!(
            read_bodies(&empty, "check").unwrap(),
            [1, 1, 0, 0, 0, 1, 1, 0]
        );
        assert_eq!(
            read_bodies(&empty, "current").unwrap(),
            [0, 0, 0, 1, 1, 1, 0, 0]
        );
        let mut deleted = request(&["D5/Gone.lean"]);
        assert_eq!(
            read_bodies(&deleted, "current").unwrap(),
            [1, 0, 0, 1, 1, 1, 1, 0]
        );
        assert_eq!(
            read_bodies(&deleted, "archive").unwrap(),
            [1, 0, 1, 1, 1, 1, 1, 0]
        );
        assert!(read_bodies(&deleted, "check").is_err());
        assert!(read_bodies(&request(&["dup", "dup"]), "current").is_err());
        assert_eq!(
            read_bodies(&request(&["Golden/Frozen/state/M.lean.json"]), "current").unwrap(),
            [1, 1, 0, 1, 1, 1, 1, 0]
        );
        assert_eq!(
            module_rows(&empty[4..]).unwrap(),
            [
                b"\x02\x07\0\0\0D5.Live".as_slice(),
                b"\x06\0\0\0\0",
                b"\x03\x04\0\0\0util\0"
            ]
            .concat()
        );
        for i in 0..deleted.len() {
            assert!(read_bodies(&deleted[..i], "archive").is_err());
        }
        for i in 4..empty.len() {
            assert!(module_rows(&empty[4..i]).is_err());
        }
        deleted.push(1);
        assert!(read_bodies(&deleted, "archive").is_err());
    }

    #[test]
    fn frozen_batches_validate_all_pairs_and_preserve_order() {
        fn field(out: &mut Vec<u8>, bytes: &[u8]) {
            out.extend_from_slice(&(bytes.len() as u32).to_le_bytes());
            out.extend_from_slice(bytes);
        }
        fn record(out: &mut Vec<u8>, id: &[u8], name: &[u8], kind: &[u8]) {
            field(out, id);
            out.extend_from_slice(&1u32.to_le_bytes());
            field(out, name);
            field(out, kind);
        }
        fn check(op: &str, mut frame: Vec<u8>, want: &[u8]) {
            assert_eq!(frozen_reply(&frame, op).unwrap(), want);
            for end in 0..frame.len() {
                assert!(frozen_reply(&frame[..end], op).is_err());
            }
            frame.push(0);
            assert!(frozen_reply(&frame, op).is_err());
        }

        let mut files = 4u32.to_le_bytes().to_vec();
        files.extend_from_slice(&u32::MAX.to_le_bytes());
        field(&mut files, b"a");
        field(&mut files, b"");
        field(&mut files, b"a");
        field(&mut files, &[0xff]);
        field(&mut files, &[0xff]);
        field(&mut files, b"b");
        files.extend_from_slice(&u32::MAX.to_le_bytes());
        check("lean-frozen-files", files, &[0, 1, 0, 0]);

        let mut records = 4u32.to_le_bytes().to_vec();
        for (id, name, kind) in [
            ("id", "α", "def"),
            ("iD", "α", "def"),
            ("id", "β", "def"),
            ("id", "α", "axiom"),
        ] {
            record(&mut records, b"id", "α".as_bytes(), b"def");
            record(
                &mut records,
                id.as_bytes(),
                name.as_bytes(),
                kind.as_bytes(),
            );
        }
        let mut invalid = records.clone();
        *invalid.last_mut().unwrap() = 0xff;
        assert!(frozen_reply(&invalid, "lean-frozen-records").is_err());
        check("lean-frozen-records", records, &[1, 0, 0, 0]);
    }

    #[test]
    fn projection_compares_complete_ordinal_keys_and_validates_the_entire_request() {
        fn frame(keys: &[&str], changes: &[&str]) -> Vec<u8> {
            let mut input = (keys.len() as u32).to_le_bytes().to_vec();
            input.extend_from_slice(&(changes.len() as u32).to_le_bytes());
            for path in keys.iter().chain(changes) {
                input.extend_from_slice(&(path.len() as u32).to_le_bytes());
                input.extend_from_slice(path.as_bytes());
            }
            input
        }
        let def = "Blueprint/X.scribe.cs";
        let registered = [def, "tools/Δ.cs"];
        assert_eq!(projection_reply(&frame(&registered, &[])), Ok(0));
        assert_eq!(
            projection_reply(&frame(&registered, &[def, "tools/δ.cs"])),
            Ok(0)
        );
        assert_eq!(
            projection_reply(&frame(&registered, &["tools/Δ.cs"])),
            Ok(1)
        );
        assert_eq!(
            projection_reply(&frame(&[], &["Golden/Projection/a.json"])),
            Ok(1)
        );
        let mut bytes = frame(&registered, &["Golden/Projection/a.json", def]);
        for end in 0..bytes.len() {
            assert!(projection_reply(&bytes[..end]).is_err());
        }
        bytes.push(0);
        assert!(projection_reply(&bytes).is_err());
        assert!(projection_reply(&frame(&[def, def], &[])).is_err());
        assert!(projection_reply(&frame(&[], &[""])).is_err());
        assert!(projection_reply(&frame(&[], &["X\0Y"])).is_err());
        assert!(projection_reply(&[255; 8]).is_err());
    }

    #[test]
    fn path_frame_counts_units_and_returns_exact_ordinal_ranges() {
        let input = [5, 0, 0, 0, 98, 0, 0, 0, 32, 0, 97, 0, 10, 0];
        let expected: Vec<u8> = [2u32, 3, 4, 0, 1]
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .collect();
        assert_eq!(path_reply(&input[..], None).unwrap(), expected);
        for len in 0..input.len() {
            assert!(path_reply(&input[..len], None).is_err());
        }
        assert!(path_reply(&[0, 0, 0, 0, 0][..], None).is_err());
        assert_eq!(path_reply(&[0, 0, 0, 0][..], None).unwrap(), [0; 4]);
    }

    #[test]
    fn affected_frame_keeps_explicit_ranges_and_indexes_the_validated_prefix() {
        let text = "tools/a\0Meta/tools-release.json\0A";
        let mut input = (text.len() as u32).to_le_bytes().to_vec();
        input.extend(text.encode_utf16().flat_map(u16::to_le_bytes));
        assert_eq!(path_reply(&input[..], Some(false)).unwrap(), [1]);
        let mut reply = vec![2];
        reply.extend(
            [3u32, 32, 33, 8, 31, 0, 7, 1, 2, 0, 1]
                .into_iter()
                .flat_map(u32::to_le_bytes),
        );
        assert_eq!(path_reply(&input[..], Some(true)).unwrap(), reply);
        for base in [false, true] {
            assert_eq!(path_reply(&[0; 4][..], Some(base)).unwrap(), [0; 5]);
            assert!(path_reply(&input[1..], Some(base)).is_err());
        }
    }

    const KNOWN: &str = "e7ad267e4634cffa184eb9f0d2e28f1469668a6bc56a438d7fa47f9355b3b5d4";

    const COMPLETE: &[u8] = &[1; 2 * 143];

    #[test]
    fn pin_reply_reaches_the_underlying_stream_before_success() {
        for last in [0, b'\n'] {
            let mut digest = [0; 32];
            digest[31] = last;
            let mut output = std::io::LineWriter::new(Vec::new());
            write_reply(&mut output, &digest).unwrap();
            assert_eq!(output.get_ref(), &digest);
        }
    }

    #[test]
    fn pin_reply_reports_a_closed_pipe_with_or_without_a_line_feed() {
        for last in [0, b'\n'] {
            let (reader, writer) = std::io::pipe().unwrap();
            drop(reader);
            let mut digest = [0; 32];
            digest[31] = last;
            let error = write_reply(std::io::LineWriter::new(writer), &digest).unwrap_err();
            assert_eq!(error.kind(), std::io::ErrorKind::BrokenPipe);
        }
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn pin_reply_reports_a_full_device() {
        let full = std::fs::File::options()
            .write(true)
            .open("/dev/full")
            .unwrap();
        let error = write_reply(std::io::LineWriter::new(full), &[0; 32]).unwrap_err();
        assert_eq!(error.kind(), std::io::ErrorKind::StorageFull);
    }

    #[test]
    fn transport_diagnostic_tolerates_a_closed_pipe() {
        let mut captured = Vec::new();
        report_error(&mut captured, "invalid pin length");
        assert_eq!(captured, b"invalid pin length\n");
        let (reader, writer) = std::io::pipe().unwrap();
        drop(reader);
        report_error(writer, "invalid pin length");
    }

    #[test]
    fn every_member_needs_both_a_change_and_an_effective_source() {
        let (previous, scoped, registration) = handoff();
        for archive in [previous, scoped] {
            let accepts =
                |facts: &[u8]| unchanged(handoff(), archive, registration, true, facts, 143);
            let mut facts = COMPLETE.to_vec();
            for i in 0..facts.len() {
                for value in [0, 2, 255] {
                    facts[i] = value;
                    assert!(!accepts(&facts), "slot {i} accepted {value}");
                }
                facts[i] = 1;
            }
            assert!(accepts(&facts));
            for length in 0..facts.len() {
                assert!(
                    !accepts(&facts[..length]),
                    "accepted prefix of {length} bytes"
                );
            }
            facts.push(1);
            assert!(!accepts(&facts));
            facts.push(1);
            assert!(!accepts(&facts));
            assert!(!accepts(b"complete"));
            assert!(!accepts(b"partial"));
            for count in [0, 142, 144] {
                let frame = vec![1; 2 * count];
                assert!(!unchanged(
                    handoff(),
                    archive,
                    registration,
                    true,
                    &frame,
                    count
                ));
            }
        }
    }

    #[test]
    fn the_frame_requires_eof_after_the_last_pair() {
        use std::io::{self, Read};
        struct Broken;
        impl Read for Broken {
            fn read(&mut self, _: &mut [u8]) -> io::Result<usize> {
                Err(io::Error::other("lost input"))
            }
        }

        assert_eq!(read_coverage(COMPLETE).unwrap(), COMPLETE);
        assert!(read_coverage(COMPLETE.chain(Broken)).is_err());
        let longer = read_coverage(COMPLETE.chain(io::repeat(1).take(1024))).unwrap();
        assert_eq!(longer.len(), COMPLETE.len() + 1);
        assert!(!covered(&longer, 143));
    }

    #[test]
    fn coverage_is_relative_to_the_declared_count() {
        assert!(covered(&[1, 1, 1, 1], 2));
        assert!(!covered(&[1, 1, 1, 1], 1));
        assert!(!covered(&[1, 1, 1, 1], 3));
        assert!(!covered(&[1, 1], usize::MAX));
        assert!(!covered(&[0, 1, 1, 0], 2));
    }

    #[test]
    fn scoped_admission_archive_requires_the_same_verified_planning_sources() {
        let archive =
            digest("1497b32181b44a7ac9adbee9cd7c48a0a6f8161c8ab09e449d594fe5b95a82db").unwrap();
        let registration =
            digest("b540ecf5bbf399eaea027126156a73d2c56ac4fccfd7654c16e855a8e379c2ae").unwrap();
        assert!(unchanged(
            handoff(),
            archive,
            registration,
            true,
            COMPLETE,
            143
        ));
        assert!(!unchanged(
            handoff(),
            archive,
            (0, registration.1),
            true,
            COMPLETE,
            143
        ));
        assert!(!unchanged(
            handoff(),
            (archive.0, 0),
            registration,
            true,
            COMPLETE,
            143
        ));
        assert!(!unchanged(
            handoff(),
            archive,
            registration,
            false,
            COMPLETE,
            143
        ));
        assert!(!unchanged(handoff(), archive, registration, true, &[], 143));
        assert!(!unchanged(
            handoff(),
            archive,
            registration,
            true,
            COMPLETE,
            142
        ));
    }

    #[test]
    fn inventory_equivalence_requires_the_full_handoff() {
        let (base, _, current) = handoff();
        assert!(unchanged(handoff(), base, current, true, COMPLETE, 143));
        assert!(!unchanged(
            handoff(),
            digest(KNOWN).unwrap(),
            current,
            true,
            COMPLETE,
            143
        ));
        assert!(!unchanged(
            handoff(),
            base,
            (current.0, 0),
            true,
            COMPLETE,
            143
        ));
        assert!(!unchanged(handoff(), base, current, false, COMPLETE, 143));
        assert!(!unchanged(handoff(), base, current, true, &[], 143));
        assert!(!unchanged(handoff(), base, current, true, COMPLETE, 142));
        assert!(!unchanged(handoff(), base, current, true, COMPLETE, 144));
    }

    #[test]
    fn release_inventory_requires_exact_digest_and_empty_current_tools() {
        let index = include_str!("tools-release-members.tsv");
        for (sha256, count) in [
            (KNOWN, 1465),
            (
                "c329d93098e252c95cc2014c9c08b43ad32c74737283a3c8dbd84c01c08a4065",
                1430,
            ),
            (
                "42a9ac3efe865630feee89869a55fd5441621462fc9451ad08f0bfc0d1192bee",
                1430,
            ),
            (
                "c11368ef8ac46a73a0f98a72e84e35a8f3561ae8451c3841fe86dfddc13d9191",
                1430,
            ),
            (
                "dda12fabcfe9bc904e47489f87f98cc5d9f4c30ac4a7fe6473b1991ed7fdb2df",
                1166,
            ),
            (
                "37bd860f7e6f87f5127aec03da5e2f89702f8d0ac70c5264d414feb76f317696",
                1166,
            ),
            (
                "181272866e1940693d80a3c940a0eb0514f4c28c0d2d849b4d3b259ab1a5c6a2",
                1164,
            ),
            (
                "1c9f1f3c57b648e3cdca00b0be6e37286357880c56ddb3ac8cdbb26cfeabe7f9",
                1149,
            ),
            (
                "656ab4b8e124554e2d83f8266db4675f905a06a2e656b6935caf4e66a5975173",
                1135,
            ),
            (
                "ec44a94eb176d886d825baed1a033d0d262f7bda44d6c7d1651e6a3755e0d590",
                1134,
            ),
            (
                "32cee32bc4dee184f0689b655e49ff797a061f2fa03afe19be24089e07134007",
                1135,
            ),
            (
                "1497b32181b44a7ac9adbee9cd7c48a0a6f8161c8ab09e449d594fe5b95a82db",
                1135,
            ),
            (
                "6b6e33a039e1e3bfd35a9003b2932cb3295c27254fd8851309d33158c3b146b0",
                1430,
            ),
            (
                "15e18152e9964d4c00ce84ad50ea8ecf30a31bff5f0f2524101161eb4d1ee510",
                1431,
            ),
            (
                "dcc168c34529be43682e40cd08e3387b1c7d7ca0e52c65044676e2f790d7b85b",
                1433,
            ),
            (
                "da5362a2b40e32bc0ae498a0d399ee49e3849474f9c988e880f0b5b54036917c",
                1443,
            ),
            (
                "9f875e4dc5273a854675d540369971c5d0e575d84ce2e38a73e1766e3b021cf0",
                1442,
            ),
            (
                "52225403dac10bdc180239ddd139fea5f1e82e6efff4ef2bf6fef929096b8a40",
                1441,
            ),
            (
                "0e9dee83bcc8a134be601e34d3eb8ad2df94bbf68c206de55a52f442e4205b52",
                1434,
            ),
            (
                "56754f49fb8c2fcb202b91fa117fa3444d62dcdc3ebca00458f442b512c4930d",
                1434,
            ),
            (
                "cee5ad9a3e5187f45687fc29a0d8305b6cf224834409c1202ca2b305270bde72",
                1443,
            ),
            (
                "95440bcf8ca4ee5fb9fb17035ccd89cd8b065a20f256b17f10474f884032c822",
                1443,
            ),
            (
                "1f5548524d5ee52f12e121bbbfaab5d1d4f8f148177d4de885956f9402ac32b8",
                1443,
            ),
            (
                "f5f854442867e8a20e32c9bbbfd3b8e85d5ca08fd6ce70185e95cd881db2b0df",
                1442,
            ),
            (
                "c28e025fb3a89371616cc0e381c2c062c5b6b7b316f6c4d5e47890c3b4826246",
                1441,
            ),
            (
                "e518315fdd2c47b93a3946b738b84b17e6c3fc96c4a87cfbb7559119b68132c8",
                1434,
            ),
            (
                "72572ffdde1c1f92555d601bc591533015893ae2c35a798b6abce8cea8759250",
                1443,
            ),
            (
                "17d5c556b6ec4a855bf2fbe719dfafe044c1335a073d87f05dfb82f207640c83",
                1443,
            ),
            (
                "9dbca25433de575534785e08248202bc5a4cfc7156d73999ab01dc393b26ba96",
                1464,
            ),
            (
                "b4701897edf78fc1c1e3f5f810306505039d97730782c2fedad65c5aa491d8cc",
                1460,
            ),
        ] {
            let known = digest(sha256).unwrap();
            let paths = select(index, known, false).unwrap().unwrap();
            assert_eq!(paths.len(), count, "{sha256}");
            assert!(paths.contains(&"tools/LICENSE"), "{sha256}");
            assert_eq!(select(index, known, true), Ok(None));
            assert_eq!(select(index, (known.0, known.1 ^ 1), false), Ok(None));
            assert_eq!(select(index, (known.0 ^ 1, known.1), false), Ok(None));
        }
    }

    #[test]
    fn incomplete_duplicate_or_invalid_records_fail() {
        let known = digest(KNOWN).unwrap();
        assert!(select("", known, false).is_err());
        for rows in [
            "2\ntools/LICENSE\n",
            "2\ntools/LICENSE\ntools/LICENSE\n",
            "1\ntools/../LICENSE\n",
            "1\ntools/\n",
            "1\nLICENSE\n",
            "0\n",
        ] {
            assert!(
                select(&format!("{KNOWN}\t{rows}"), known, false).is_err(),
                "{rows:?}"
            );
        }
        let release = format!("{KNOWN}\t1\ntools/LICENSE\n");
        assert!(select(&format!("{release}\n{release}"), known, false).is_err());
        let other = format!("{:064x}\t1\ntools/README\n", 1);
        assert_eq!(
            select(&format!("{other}\n{release}"), known, false),
            Ok(Some(vec!["tools/LICENSE"]))
        );
    }
}
