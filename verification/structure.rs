#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

// Path equality uses the original GID bytes with exactly one fixed suffix.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (path@ == gid@ + ".scribe.json".spec_bytes()),
))]
fn canonical_path(gid: &[u8], path: &[u8]) -> bool {
    let suffix = ".scribe.json".as_bytes();
    if path.len() < gid.len() || path.len() - gid.len() != suffix.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= path.len(), path.len() == gid.len() + suffix.len(),
            suffix@ == ".scribe.json".spec_bytes(),
            forall|j: int| 0 <= j < i ==> (#[trigger] path@[j]) ==
                (gid@ + ".scribe.json".spec_bytes())[j],
        decreases path.len() - i,
    ))]
    while i < path.len() {
        let expected = if i < gid.len() {
            gid[i]
        } else {
            suffix[i - gid.len()]
        };
        if path[i] != expected {
            return false;
        }
        i += 1;
    }
    #[cfg(verus_keep_ghost)]
    proof! { assert(path@ =~= gid@ + ".scribe.json".spec_bytes()); }
    true
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn fresh(ids: Seq<usize>, i: int) -> bool
        recommends 0 <= i < ids.len()
    {
        ids[i] < ids.len() && !(exists|j: int| 0 <= j < i && ids[j] == ids[i])
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result <= ids.len(),
    forall|i: int| 0 <= i < result ==> #[trigger] fresh(ids@, i),
    result < ids.len() ==> !fresh(ids@, result as int),
))]
fn repeated(ids: &[usize]) -> usize {
    let mut seen = Vec::<bool>::new();
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant seen.len() <= ids.len(),
            forall|j: int| 0 <= j < seen.len() ==> !(#[trigger] seen@[j]),
        decreases ids.len() - seen.len(),
    ))]
    while seen.len() < ids.len() {
        seen.push(false);
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= ids.len(), seen.len() == ids.len(),
            forall|j: int| 0 <= j < i ==> #[trigger] fresh(ids@, j),
            forall|k: usize| k < ids.len() ==> (#[trigger] seen@[k as int]) ==
                (exists|p: int| 0 <= p < i && ids@[p] == k),
        decreases ids.len() - i,
    ))]
    while i < ids.len() {
        let id = ids[i];
        if id >= ids.len() || seen[id] {
            return i;
        }
        seen[id] = true;
        i += 1;
    }
    i
}

#[cfg_attr(test, derive(Debug, PartialEq))]
#[derive(Copy, Clone)]
enum Row {
    Valid,
    InvalidGid,
    NonModule,
    Inconsistent,
}

// The engine supplies the parse result. A valid coordinate may still name
// another plane or a declaration, which has a distinct legacy diagnostic.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == Row::InvalidGid) == !parsed,
    (result == Row::NonModule) == (parsed && (!formal || selector)),
    (result == Row::Inconsistent) == (parsed && formal && !selector && !(path_matches && ascending && digest)),
    (result == Row::Valid) == (parsed && formal && !selector && path_matches && ascending && digest),
))]
fn classify(
    parsed: bool,
    formal: bool,
    selector: bool,
    path_matches: bool,
    ascending: bool,
    digest: bool,
) -> Row {
    if !parsed {
        Row::InvalidGid
    } else if !formal || selector {
        Row::NonModule
    } else if !path_matches || !ascending || !digest {
        Row::Inconsistent
    } else {
        Row::Valid
    }
}

#[cfg_attr(test, derive(Debug, PartialEq))]
enum Fault {
    Count,
    Gid(usize),
    Path(usize),
    Row(usize, Row),
    None,
}

// Select by validation phase first, then by the earliest offending slot.
// Retain the row error category when returning the offending index.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    match result {
        Fault::Count => count != rows.len() || gids.len() != rows.len() || paths.len() != rows.len(),
        Fault::Gid(i) => count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && i < gids.len() && !fresh(gids@, i as int)
            && forall|j: int| 0 <= j < i ==> #[trigger] fresh(gids@, j),
        Fault::Path(i) => count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && (forall|j: int| 0 <= j < gids.len() ==> #[trigger] fresh(gids@, j))
            && i < paths.len() && !fresh(paths@, i as int)
            && forall|j: int| 0 <= j < i ==> #[trigger] fresh(paths@, j),
        Fault::Row(i, code) => count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && (forall|j: int| 0 <= j < gids.len() ==> #[trigger] fresh(gids@, j) && #[trigger] fresh(paths@, j))
            && i < rows.len() && rows@[i as int] != Row::Valid && code == rows@[i as int]
            && forall|j: int| 0 <= j < i ==> (#[trigger] rows@[j]) == Row::Valid,
        Fault::None => count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && forall|j: int| 0 <= j < rows.len() ==> #[trigger] fresh(gids@, j)
                && #[trigger] fresh(paths@, j) && rows@[j] == Row::Valid,
    },
))]
fn first_fault(count: i32, gids: &[usize], paths: &[usize], rows: &[Row]) -> Fault {
    if count < 0
        || count as usize != rows.len()
        || gids.len() != rows.len()
        || paths.len() != rows.len()
    {
        return Fault::Count;
    }
    let g = repeated(gids);
    if g < gids.len() {
        return Fault::Gid(g);
    }
    let p = repeated(paths);
    if p < paths.len() {
        return Fault::Path(p);
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= rows.len(),
            count == rows.len(), gids.len() == rows.len(), paths.len() == rows.len(),
            forall|j: int| 0 <= j < gids.len() ==> #[trigger] fresh(gids@, j),
            forall|j: int| 0 <= j < paths.len() ==> #[trigger] fresh(paths@, j),
            forall|j: int| 0 <= j < i ==> (#[trigger] rows@[j]) == Row::Valid,
        decreases rows.len() - i,
    ))]
    while i < rows.len() {
        if !matches!(rows[i], Row::Valid) {
            return Fault::Row(i, rows[i]);
        }
        i += 1;
    }
    Fault::None
}

#[cfg(not(verus_keep_ghost))]
pub(super) mod wire {
    use super::{canonical_path, classify, first_fault, repeated, Fault, Row};
    use crate::same_digest;
    use std::{
        collections::HashMap,
        io::{BufRead, Write},
    };

    type Failure = (u8, String);

    fn invalid() -> Failure {
        (2, "Invalid fetch structure frame".into())
    }

    // Arbitrary names may contain tabs and newlines. The reader sends strict
    // UTF-8 encoded as uppercase hex, including the empty string.
    fn decode(value: &str) -> Result<String, Failure> {
        fn digit(c: u8) -> Result<u8, Failure> {
            match c {
                b'0'..=b'9' => Ok(c - b'0'),
                b'A'..=b'F' => Ok(c - b'A' + 10),
                _ => Err(invalid()),
            }
        }
        let mut bytes = Vec::with_capacity(value.len() / 2);
        let pairs = value.as_bytes().chunks_exact(2);
        if !pairs.remainder().is_empty() {
            return Err(invalid());
        }
        for pair in pairs {
            bytes.push(digit(pair[0])? * 16 + digit(pair[1])?);
        }
        String::from_utf8(bytes).map_err(|_| invalid())
    }

    fn frame<'a>(input: &mut impl BufRead, line: &'a mut String) -> Result<Vec<&'a str>, Failure> {
        line.clear();
        input.read_line(line).map_err(|_| invalid())?;
        Ok(line
            .strip_suffix('\n')
            .ok_or_else(invalid)?
            .split('\t')
            .collect())
    }

    // Equal names share an in-range ID. Keep the original enumeration order.
    fn slots<'a>(values: impl Iterator<Item = &'a str>) -> Vec<usize> {
        let mut first = HashMap::new();
        values
            .enumerate()
            .map(|(i, key)| *first.entry(key).or_insert(i))
            .collect()
    }

    fn fields(names: &[&str], expected: &[&str]) -> Result<bool, Failure> {
        let names = names
            .iter()
            .map(|s| decode(s))
            .collect::<Result<Vec<_>, _>>()?;
        Ok(names.len() == expected.len()
            && expected
                .iter()
                .all(|key| names.iter().any(|name| name == key)))
    }

    fn reject(reply: &mut impl Write, reason: &str) -> Failure {
        if writeln!(reply, "{reason}").is_err() {
            return invalid();
        }
        (2, "Pack reader ignored a rejected structure".into())
    }

    fn decide(reply: &mut impl Write, kind: &str, valid: bool) -> Result<(), Failure> {
        if !valid {
            return Err(reject(reply, &format!("bad {kind}")));
        }
        writeln!(reply, "ok {kind}").map_err(|_| invalid())
    }

    fn archive(input: &mut impl BufRead, reply: &mut impl Write) -> Result<(), Failure> {
        let mut line = String::new();
        let frame = frame(input, &mut line)?;
        let ["archive", names @ ..] = frame.as_slice() else {
            return Err(invalid());
        };
        let names = names
            .iter()
            .map(|s| decode(s))
            .collect::<Result<Vec<_>, _>>()?;
        let duplicate = repeated(&slots(names.iter().map(String::as_str)));
        if duplicate < names.len() {
            return Err(reject(reply, &format!("path {duplicate}")));
        }
        if !names.iter().any(|name| name == "manifest.json") {
            return Err(reject(reply, "missing"));
        }
        decide(reply, "archive", true)
    }

    fn rows(count: &str, data: &[&str], observed: usize) -> Result<Fault, Failure> {
        let declared = count.parse::<i32>().map_err(|_| invalid())?;
        if declared.to_string() != count
            || !data.len().is_multiple_of(4)
            || data.len() / 4 != observed
        {
            return Err(invalid());
        }
        let mut status = Vec::with_capacity(observed);
        let mut previous: Option<String> = None;
        for row in data.chunks_exact(4) {
            let parsed = match row[0] {
                "0" => false,
                "1" => true,
                _ => return Err(invalid()),
            };
            let gid = decode(row[1])?;
            let path = decode(row[2])?;
            let digest = decode(row[3])?;
            let formal = gid
                .strip_prefix("D5/")
                .and_then(|rest| rest.split_once('/'))
                .is_some_and(|(plane, _)| !matches!(plane, "B" | "E" | "C" | "L" | "P"));
            let selector = gid
                .rsplit('/')
                .next()
                .is_some_and(|leaf| leaf.contains('.'));
            // Preserve StringComparer.Ordinal even for malformed, non-ASCII paths.
            let ascending = previous
                .as_ref()
                .is_none_or(|p| p.encode_utf16().cmp(path.encode_utf16()).is_lt());
            status.push(classify(
                parsed,
                formal,
                selector,
                canonical_path(gid.as_bytes(), path.as_bytes()),
                ascending,
                same_digest(digest.as_bytes(), digest.as_bytes()),
            ));
            previous = Some(path);
        }
        // Strict encoding is injective, so the wire keys preserve ordinal identity.
        let gids = slots(data.chunks_exact(4).map(|row| row[1]));
        let paths = slots(data.chunks_exact(4).map(|row| row[2]));
        Ok(first_fault(declared, &gids, &paths, &status))
    }

    pub(crate) fn verify(
        input: &mut impl BufRead,
        reply: &mut impl Write,
    ) -> Result<(usize, String), Failure> {
        archive(input, reply)?;
        let mut line = String::new();
        let root = frame(input, &mut line)?;
        let ["root", names @ ..] = root.as_slice() else {
            return Err(invalid());
        };
        decide(
            reply,
            "root",
            fields(
                names,
                &["schema", "version", "entryCount", "entries", "totalSha256"],
            )?,
        )?;
        let schema = frame(input, &mut line)?;
        let ["schema", name] = schema.as_slice() else {
            return Err(invalid());
        };
        decide(
            reply,
            "schema",
            decode(name)? == "trureturing.scribe.resource-pack",
        )?;
        let version = frame(input, &mut line)?;
        let ["version", number] = version.as_slice() else {
            return Err(invalid());
        };
        decide(reply, "version", *number == "3")?;
        let mut observed = 0;
        loop {
            match frame(input, &mut line)?.as_slice() {
                ["fields", names @ ..] => {
                    decide(reply, "fields", fields(names, &["path", "gid", "sha256"])?)?;
                    observed += 1;
                }
                ["rows", count, data @ ..] => {
                    let decision = rows(count, data, observed)?;
                    let reason = match decision {
                        Fault::None => break,
                        Fault::Count => "count".to_owned(),
                        Fault::Gid(i) => format!("gid {i}"),
                        Fault::Path(i) => format!("path {i}"),
                        Fault::Row(i, Row::InvalidGid) => format!("invalid {i}"),
                        Fault::Row(i, Row::NonModule) => format!("module {i}"),
                        Fault::Row(i, Row::Inconsistent) => format!("row {i}"),
                        Fault::Row(_, Row::Valid) => return Err(invalid()),
                    };
                    return Err(reject(reply, &reason));
                }
                _ => return Err(invalid()),
            }
        }
        decide(reply, "rows", true)?;
        let syntax = frame(input, &mut line)?;
        let ["syntax", value] = syntax.as_slice() else {
            return Err(invalid());
        };
        let total = decode(value)?;
        decide(
            reply,
            "syntax",
            same_digest(total.as_bytes(), total.as_bytes()),
        )?;
        Ok((observed, total))
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn first_repetition_matches_ordinal_scan_for_every_short_sequence() {
            for n in 0..=6 {
                for mut code in 0..4usize.pow(n) {
                    let input: Vec<_> = (0..n)
                        .map(|_| {
                            let name = ["", "A", "a", "Ω"][code % 4];
                            code /= 4;
                            name
                        })
                        .collect();
                    let expected = (0..input.len())
                        .find(|&i| input[..i].contains(&input[i]))
                        .unwrap_or(input.len());
                    assert_eq!(repeated(&slots(input.iter().copied())), expected);
                }
            }
        }

        #[test]
        fn phase_order_beats_earlier_row_positions() {
            let unique = [0, 1, 2];
            let gids = [0, 1, 1];
            let paths = [0, 0, 2];
            let bad = [Row::NonModule, Row::InvalidGid, Row::Inconsistent];
            for n in [i32::MIN, -1, 0, 2, 4, i32::MAX] {
                assert_eq!(first_fault(n, &gids, &paths, &bad), Fault::Count);
            }
            assert_eq!(first_fault(3, &gids, &paths, &bad), Fault::Gid(2));
            assert_eq!(first_fault(3, &unique, &paths, &bad), Fault::Path(1));
            assert_eq!(
                first_fault(3, &unique, &unique, &bad),
                Fault::Row(0, Row::NonModule)
            );
            assert_eq!(
                first_fault(3, &unique, &unique, &[Row::Valid; 3]),
                Fault::None
            );
            assert_eq!(first_fault(0, &[], &[], &[]), Fault::None);
        }

        fn hex(s: &str) -> String {
            s.bytes().map(|b| format!("{b:02X}")).collect()
        }

        #[test]
        fn rows_preserve_gid_class_path_and_digest_diagnostics() {
            let digest = "a".repeat(64);
            let gid = "D5/S0/Test/A";
            let path = "D5/S0/Test/A.scribe.json";
            let check = |parsed: &str, name: &str, file: &str, sha: &str| {
                rows("1", &[parsed, &hex(name), &hex(file), &hex(sha)], 1).unwrap()
            };
            assert_eq!(check("1", gid, path, &digest), Fault::None);
            assert_eq!(check("0", "bad", "bad", ""), Fault::Row(0, Row::InvalidGid));
            for non_module in [
                "D5/B/S0/Test/A",
                "D5/E/x",
                "D5/C/x",
                "D5/L/x",
                "D5/P/x",
                "D5/S0/Test/A.α",
            ] {
                assert_eq!(
                    check("1", non_module, path, &digest),
                    Fault::Row(0, Row::NonModule)
                );
            }
            for p in [
                "",
                "D5/S0/Test/B.scribe.json",
                "D5/S0/Test/A.scribe.JSON",
                "D5/S0/Test/A.scribe.json\n",
            ] {
                assert_eq!(
                    check("1", gid, p, &digest),
                    Fault::Row(0, Row::Inconsistent)
                );
            }
            assert_eq!(
                check("1", gid, path, &digest.to_uppercase()),
                Fault::Row(0, Row::Inconsistent)
            );
            for g in ["D5/X_Frontier/A", "D5/S4/Deep/More/Levels/Z"] {
                assert_eq!(
                    check("1", g, &format!("{g}.scribe.json"), &digest),
                    Fault::None
                );
            }
        }

        #[test]
        fn invalid_or_truncated_wire_observations_never_authorize_structure() {
            for frame in [
                "",
                "archive\n",
                "archive\t00",
                "archive\tFF\n",
                "archive\tab\n",
                "archive\t111\n",
                "archive\t00\t00\n",
                "total\t00\n",
            ] {
                let mut reply = Vec::new();
                assert!(verify(&mut frame.as_bytes(), &mut reply).is_err());
                assert!(!reply.starts_with(b"ok "));
            }
            let archive = format!("archive\t{}\n", hex("manifest.json"));
            assert!(verify(&mut archive.as_bytes(), &mut &mut [][..]).is_err());
            let root = format!(
                "{archive}root\t{}\t{}\t{}\t{}\t{}\n",
                hex("schema"),
                hex("schema"),
                hex("entryCount"),
                hex("entries"),
                hex("totalSha256")
            );
            let mut reply = Vec::new();
            assert!(verify(&mut root.as_bytes(), &mut reply).is_err());
            assert_eq!(reply, b"ok archive\nbad root\n");
            assert!(rows("0", &[], 1).is_err());
            assert!(rows("00", &[], 0).is_err());
            assert!(rows("1", &["1", "41", "41"], 1).is_err());
            assert!(rows("1", &["2", "41", "41", "41"], 1).is_err());
        }
    }
}
