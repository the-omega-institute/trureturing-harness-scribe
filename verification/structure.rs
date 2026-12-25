#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

use crate::{bytes::same, same_digest};

#[cfg(verus_keep_ghost)]
verus! {
    spec fn named(names: Seq<String>, i: int, key: Seq<u8>) -> bool {
        0 <= i < names.len() && vstd::utf8::encode_utf8(names[i]@) == key
    }

    spec fn once(names: Seq<String>, key: Seq<u8>) -> bool {
        (exists|i: int| named(names, i, key))
            && (forall|i: int, j: int| named(names, i, key) && named(names, j, key) ==> i == j)
    }
}

// Decode all names before deciding, retaining repetitions and ordinal identity.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result <= names.len(),
    result < names.len() ==> start <= result && named(names@, result as int, key@),
    forall|i: int| start <= i < result ==> !named(names@, i, key@),
))]
fn first_name(names: &[String], key: &[u8], start: usize) -> usize {
    let mut i = start;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant start <= i, forall|j: int| start <= j < i ==> !named(names@, j, key@),
        decreases names.len() - i,
    ))]
    while i < names.len() {
        let name: &str = &names[i];
        if same(name.as_bytes(), key) {
            return i;
        }
        i += 1;
    }
    names.len()
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == once(names@, key@),
))]
fn exactly_once(names: &[String], key: &[u8]) -> bool {
    let i = first_name(names, key, 0);
    i < names.len() && first_name(names, key, i + 1) == names.len()
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (exists|i: int| named(names@, i, "manifest.json".spec_bytes())),
))]
fn has_manifest(names: &[String]) -> bool {
    first_name(names, "manifest.json".as_bytes(), 0) < names.len()
}

// The fixed arity leaves no room for an unrecognized field.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (names.len() == 5 && once(names@, "schema".spec_bytes())
        && once(names@, "version".spec_bytes()) && once(names@, "entryCount".spec_bytes())
        && once(names@, "entries".spec_bytes()) && once(names@, "totalSha256".spec_bytes())),
))]
fn root_fields(names: &[String]) -> bool {
    names.len() == 5
        && exactly_once(names, "schema".as_bytes())
        && exactly_once(names, "version".as_bytes())
        && exactly_once(names, "entryCount".as_bytes())
        && exactly_once(names, "entries".as_bytes())
        && exactly_once(names, "totalSha256".as_bytes())
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (names.len() == 3 && once(names@, "path".spec_bytes())
        && once(names@, "gid".spec_bytes()) && once(names@, "sha256".spec_bytes())),
))]
fn entry_fields(names: &[String]) -> bool {
    names.len() == 3
        && exactly_once(names, "path".as_bytes())
        && exactly_once(names, "gid".as_bytes())
        && exactly_once(names, "sha256".as_bytes())
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (name@ == "trureturing.scribe.resource-pack".spec_bytes()),
))]
fn supported_schema(name: &[u8]) -> bool {
    same(name, "trureturing.scribe.resource-pack".as_bytes())
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (number@ == "3".spec_bytes()),
))]
fn supported_version(number: &[u8]) -> bool {
    same(number, "3".as_bytes())
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (words == 4 * fields),
))]
fn complete_rows(words: usize, fields: usize) -> bool {
    words.is_multiple_of(4) && words / 4 == fields
}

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
    pub(super) open spec fn fresh(ids: Seq<usize>, i: int) -> bool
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

// Interpret the sentinel here, before any archive or member-list reply.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    match result {
        Ok(()) => forall|i: int| 0 <= i < ids.len() ==> #[trigger] fresh(ids@, i),
        Err(i) => i < ids.len() && !fresh(ids@, i as int)
            && forall|j: int| 0 <= j < i ==> #[trigger] fresh(ids@, j),
    },
))]
pub(super) fn unique_ids(ids: &[usize]) -> Result<(), usize> {
    let duplicate = repeated(ids);
    if duplicate < ids.len() {
        Err(duplicate)
    } else {
        Ok(())
    }
}

#[cfg_attr(test, derive(Debug, PartialEq))]
enum Archive {
    Duplicate(usize),
    MissingManifest,
    Accepted,
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn unique_so_far(names: Seq<String>, i: int) -> bool
        recommends 0 <= i < names.len()
    {
        !(exists|j: int| 0 <= j < i && (#[trigger] names[j])@ == names[i]@)
    }
}

// The wire interns equal decoded strings to equal in-range IDs. Given that
// representation, prove the first fault against the original ordered names.
#[cfg_attr(verus_keep_ghost, verus_spec(result =>
    requires
        ids.len() == names.len(),
        forall|i: int| 0 <= i < ids.len() ==> ids@[i] < ids.len(),
        forall|i: int, j: int| 0 <= i < j < ids.len() ==>
            ((#[trigger] ids@[i]) == (#[trigger] ids@[j])) == (names@[i]@ == names@[j]@),
    ensures
        forall|i: usize| (result == Archive::Duplicate(i)) ==
            (i < names.len() && !(#[trigger] unique_so_far(names@, i as int))
                && forall|j: int| 0 <= j < i ==> #[trigger] unique_so_far(names@, j)),
        (result == Archive::MissingManifest) ==
            ((forall|j: int| 0 <= j < names.len() ==> #[trigger] unique_so_far(names@, j))
                && !(exists|j: int| named(names@, j, "manifest.json".spec_bytes()))),
        (result == Archive::Accepted) ==
            ((forall|j: int| 0 <= j < names.len() ==> #[trigger] unique_so_far(names@, j))
                && (exists|j: int| named(names@, j, "manifest.json".spec_bytes()))),
))]
fn archive_decision(names: &[String], ids: &[usize]) -> Archive {
    #[cfg(verus_keep_ghost)]
    proof! {
        assert forall|i: int| 0 <= i < names.len() implies
            (#[trigger] unique_so_far(names@, i)) == fresh(ids@, i) by {
            assert forall|j: int| #![trigger ids@[j]] #![trigger names@[j]] 0 <= j < i implies
                (ids@[j] == ids@[i]) == (names@[j]@ == names@[i]@) by {}
        }
    }
    if let Err(i) = unique_ids(ids) {
        #[cfg(verus_keep_ghost)]
        proof! { assert(!unique_so_far(names@, i as int)); }
        Archive::Duplicate(i)
    } else if !has_manifest(names) {
        Archive::MissingManifest
    } else {
        Archive::Accepted
    }
}

#[cfg_attr(test, derive(Debug, PartialEq))]
#[derive(Copy, Clone)]
enum Row {
    Valid,
    InvalidGid,
    NonModule,
    Inconsistent,
}

struct DecodedRow<'a> {
    parsed: bool,
    gid: &'a [u8],
    theory: &'a [u8],
    plane: Option<&'a [u8]>,
    leaf: &'a [u8],
    path: &'a [u8],
    ordinal: &'a [u16],
    digest: &'a [u8],
}

// Splitting the GID and encoding paths as UTF-16 are wire conversions.
// Decide plane membership, selectors and ordinal order on those values.
#[cfg(verus_keep_ghost)]
verus! {
    spec fn formal_plane(row: &DecodedRow) -> bool {
        row.theory@ == "D5".spec_bytes() && match row.plane {
            None => false,
            Some(p) => p@ != "B".spec_bytes() && p@ != "E".spec_bytes()
                && p@ != "C".spec_bytes() && p@ != "L".spec_bytes() && p@ != "P".spec_bytes(),
        }
    }

    spec fn module(row: &DecodedRow) -> bool {
        formal_plane(row) && !row.leaf@.contains(46u8)
    }

    spec fn consistent(row: &DecodedRow, previous: Option<&[u16]>) -> bool {
        row.path@ == row.gid@ + ".scribe.json".spec_bytes()
            && (match previous { Some(p) => before(p@, row.ordinal@), None => true })
            && crate::digest(row.digest)
    }

    spec fn before(left: Seq<u16>, right: Seq<u16>) -> bool {
        (left.len() < right.len()
            && forall|j: int| 0 <= j < left.len() ==> (#[trigger] left[j]) == right[j])
        || (exists|i: int| 0 <= i < left.len() && i < right.len() && left[i] < right[i]
            && forall|j: int| 0 <= j < i ==> (#[trigger] left[j]) == right[j])
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == formal_plane(row),
))]
fn formal_plane_name(row: &DecodedRow) -> bool {
    same(row.theory, "D5".as_bytes())
        && match row.plane {
            None => false,
            Some(p) => {
                !same(p, "B".as_bytes())
                    && !same(p, "E".as_bytes())
                    && !same(p, "C".as_bytes())
                    && !same(p, "L".as_bytes())
                    && !same(p, "P".as_bytes())
            }
        }
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == leaf@.contains(46u8),
))]
fn has_selector(leaf: &[u8]) -> bool {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= leaf.len(), forall|j: int| 0 <= j < i ==> leaf@[j] != 46,
        decreases leaf.len() - i,
    ))]
    while i < leaf.len() {
        // ASCII period separates a declaration from its module.
        if leaf[i] == 46 {
            return true;
        }
        i += 1;
    }
    false
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == before(left@, right@),
))]
fn ordinal_before(left: &[u16], right: &[u16]) -> bool {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= left.len(), i <= right.len(),
            forall|j: int| 0 <= j < i ==> (#[trigger] left@[j]) == right@[j],
        decreases left.len() - i,
    ))]
    while i < left.len() && i < right.len() {
        if left[i] != right[i] {
            return left[i] < right[i];
        }
        i += 1;
    }
    i < right.len()
}

// The engine supplies the parse result. A valid coordinate may still name
// another plane or a declaration, which has a distinct legacy diagnostic.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == Row::InvalidGid) == !row.parsed,
    (result == Row::NonModule) == (row.parsed && !module(row)),
    (result == Row::Inconsistent) == (row.parsed && module(row) && !consistent(row, previous)),
    (result == Row::Valid) == (row.parsed && module(row) && consistent(row, previous)),
))]
fn classify(row: &DecodedRow, previous: Option<&[u16]>) -> Row {
    if !row.parsed {
        return Row::InvalidGid;
    }
    if !formal_plane_name(row) || has_selector(row.leaf) {
        return Row::NonModule;
    }
    let ascending = match previous {
        None => true,
        Some(p) => ordinal_before(p, row.ordinal),
    };
    if canonical_path(row.gid, row.path) && ascending && same_digest(row.digest, row.digest) {
        Row::Valid
    } else {
        Row::Inconsistent
    }
}

#[cfg_attr(test, derive(Debug, PartialEq))]
enum Fault {
    InvalidFrame,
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
        Fault::InvalidFrame => words != 4 * fields || fields != rows.len(),
        Fault::Count => words == 4 * fields && fields == rows.len()
            && (count != rows.len() || gids.len() != rows.len() || paths.len() != rows.len()),
        Fault::Gid(i) => words == 4 * fields && fields == rows.len()
            && count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && i < gids.len() && !fresh(gids@, i as int)
            && forall|j: int| 0 <= j < i ==> #[trigger] fresh(gids@, j),
        Fault::Path(i) => words == 4 * fields && fields == rows.len()
            && count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && (forall|j: int| 0 <= j < gids.len() ==> #[trigger] fresh(gids@, j))
            && i < paths.len() && !fresh(paths@, i as int)
            && forall|j: int| 0 <= j < i ==> #[trigger] fresh(paths@, j),
        Fault::Row(i, code) => words == 4 * fields && fields == rows.len()
            && count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && (forall|j: int| 0 <= j < gids.len() ==> #[trigger] fresh(gids@, j) && #[trigger] fresh(paths@, j))
            && i < rows.len() && rows@[i as int] != Row::Valid && code == rows@[i as int]
            && forall|j: int| 0 <= j < i ==> (#[trigger] rows@[j]) == Row::Valid,
        Fault::None => words == 4 * fields && fields == rows.len()
            && count == rows.len() && gids.len() == rows.len() && paths.len() == rows.len()
            && forall|j: int| 0 <= j < rows.len() ==> #[trigger] fresh(gids@, j)
                && #[trigger] fresh(paths@, j) && rows@[j] == Row::Valid,
    },
))]
fn first_fault(
    words: usize,
    fields: usize,
    count: i32,
    gids: &[usize],
    paths: &[usize],
    rows: &[Row],
) -> Fault {
    if !complete_rows(words, fields) || fields != rows.len() {
        return Fault::InvalidFrame;
    }
    if count < 0
        || count as usize != rows.len()
        || gids.len() != rows.len()
        || paths.len() != rows.len()
    {
        return Fault::Count;
    }
    if let Err(g) = unique_ids(gids) {
        return Fault::Gid(g);
    }
    if let Err(p) = unique_ids(paths) {
        return Fault::Path(p);
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= rows.len(), words == 4 * fields, fields == rows.len(),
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
    use super::{
        archive_decision, classify, entry_fields, first_fault, root_fields, supported_schema,
        supported_version, Archive, DecodedRow, Fault, Row,
    };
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
    pub(crate) fn slots<'a>(values: impl Iterator<Item = &'a str>) -> Vec<usize> {
        let mut first = HashMap::new();
        values
            .enumerate()
            .map(|(i, key)| *first.entry(key).or_insert(i))
            .collect()
    }

    fn decode_names(names: &[&str]) -> Result<Vec<String>, Failure> {
        names.iter().map(|s| decode(s)).collect()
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
        let names = decode_names(names)?;
        let ids = slots(names.iter().map(String::as_str));
        match archive_decision(&names, &ids) {
            Archive::Duplicate(i) => Err(reject(reply, &format!("path {i}"))),
            Archive::MissingManifest => Err(reject(reply, "missing")),
            Archive::Accepted => decide(reply, "archive", true),
        }
    }

    fn rows(count: &str, data: &[&str], observed: usize) -> Result<Fault, Failure> {
        let declared = count.parse::<i32>().map_err(|_| invalid())?;
        if declared.to_string() != count {
            return Err(invalid());
        }
        let mut status = Vec::with_capacity(data.len() / 4);
        let mut previous = Vec::new();
        let mut units = Vec::new();
        for row in data.chunks_exact(4) {
            let parsed = match row[0] {
                "0" => false,
                "1" => true,
                _ => return Err(invalid()),
            };
            let gid = decode(row[1])?;
            let path = decode(row[2])?;
            let digest = decode(row[3])?;
            // A plane is the middle component, so it needs both separators.
            let mut parts = gid.splitn(3, '/');
            let theory = parts.next().unwrap_or_default();
            let plane = parts
                .next()
                .zip(parts.next())
                .map(|(name, _)| name.as_bytes());
            let leaf = gid.rsplit_once('/').map_or(gid.as_str(), |(_, leaf)| leaf);
            units.clear();
            units.extend(path.encode_utf16());
            let decoded = DecodedRow {
                parsed,
                gid: gid.as_bytes(),
                theory: theory.as_bytes(),
                plane,
                leaf: leaf.as_bytes(),
                path: path.as_bytes(),
                ordinal: &units,
                digest: digest.as_bytes(),
            };
            let prior = (!status.is_empty()).then_some(previous.as_slice());
            status.push(classify(&decoded, prior));
            std::mem::swap(&mut previous, &mut units);
        }
        // Strict encoding is injective, so the wire keys preserve ordinal identity.
        let gids = slots(data.chunks_exact(4).map(|row| row[1]));
        let paths = slots(data.chunks_exact(4).map(|row| row[2]));
        match first_fault(data.len(), observed, declared, &gids, &paths, &status) {
            Fault::InvalidFrame => Err(invalid()),
            decision => Ok(decision),
        }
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
        decide(reply, "root", root_fields(&decode_names(names)?))?;
        let schema = frame(input, &mut line)?;
        let ["schema", name] = schema.as_slice() else {
            return Err(invalid());
        };
        decide(reply, "schema", supported_schema(decode(name)?.as_bytes()))?;
        let version = frame(input, &mut line)?;
        let ["version", number] = version.as_slice() else {
            return Err(invalid());
        };
        decide(reply, "version", supported_version(number.as_bytes()))?;
        let mut observed = 0;
        loop {
            match frame(input, &mut line)?.as_slice() {
                ["fields", names @ ..] => {
                    decide(reply, "fields", entry_fields(&decode_names(names)?))?;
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
                        Fault::InvalidFrame | Fault::Row(_, Row::Valid) => return Err(invalid()),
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
        use super::super::repeated;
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
        fn duplicate_archive_names_win_even_without_a_manifest() {
            for n in 0..=5 {
                for mut code in 0..5usize.pow(n) {
                    let names: Vec<_> = (0..n)
                        .map(|_| {
                            let name = ["", "Ω", "a", "manifest.json", "Manifest.json"][code % 5];
                            code /= 5;
                            name.to_owned()
                        })
                        .collect();
                    let expected = match (0..names.len()).find(|&i| names[..i].contains(&names[i]))
                    {
                        Some(i) => Archive::Duplicate(i),
                        None if names.iter().any(|s| s == "manifest.json") => Archive::Accepted,
                        None => Archive::MissingManifest,
                    };
                    let ids = slots(names.iter().map(String::as_str));
                    assert_eq!(archive_decision(&names, &ids), expected, "{names:?}");
                }
            }
        }

        #[test]
        fn phase_order_beats_earlier_row_positions() {
            let unique = [0, 1, 2];
            let gids = [0, 1, 1];
            let paths = [0, 0, 2];
            let bad = [Row::NonModule, Row::InvalidGid, Row::Inconsistent];
            for (words, fields) in [(12, 2), (11, 3), (8, 2), (0, usize::MAX)] {
                assert_eq!(
                    first_fault(words, fields, -1, &gids, &paths, &bad),
                    Fault::InvalidFrame
                );
            }
            for n in [i32::MIN, -1, 0, 2, 4, i32::MAX] {
                assert_eq!(first_fault(12, 3, n, &gids, &paths, &bad), Fault::Count);
            }
            assert_eq!(first_fault(12, 3, 3, &gids, &paths, &bad), Fault::Gid(2));
            assert_eq!(first_fault(12, 3, 3, &unique, &paths, &bad), Fault::Path(1));
            assert_eq!(
                first_fault(12, 3, 3, &unique, &unique, &bad),
                Fault::Row(0, Row::NonModule)
            );
            assert_eq!(
                first_fault(12, 3, 3, &unique, &unique, &[Row::Valid; 3]),
                Fault::None
            );
            assert_eq!(first_fault(0, 0, 0, &[], &[], &[]), Fault::None);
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
                "D6/S0/Test/A",
                "D5/S0",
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
        fn path_order_uses_utf16_even_when_utf8_orders_the_pair_differently() {
            let check = |left: &str, right: &str| {
                let mut data = Vec::new();
                for suffix in [left, right] {
                    let gid = format!("D5/S0/Test/{suffix}");
                    data.extend([
                        "1".into(),
                        hex(&gid),
                        hex(&format!("{gid}.scribe.json")),
                        hex(&"a".repeat(64)),
                    ]);
                }
                let words: Vec<_> = data.iter().map(String::as_str).collect();
                rows("2", &words, 2).unwrap()
            };
            assert_eq!(check("😀", "\u{e000}"), Fault::None);
            assert_eq!(check("\u{e000}", "😀"), Fault::Row(1, Row::Inconsistent));
        }

        #[test]
        fn field_order_is_irrelevant_but_each_key_must_appear_once() {
            fn check(keys: &[&str], accept: fn(&[String]) -> bool) {
                let mut alphabet = keys.to_vec();
                alphabet.push("unknown");
                for mut code in 0..alphabet.len().pow(keys.len() as u32) {
                    let names: Vec<_> = keys
                        .iter()
                        .map(|_| {
                            let name = alphabet[code % alphabet.len()];
                            code /= alphabet.len();
                            name.to_owned()
                        })
                        .collect();
                    let mut sorted: Vec<_> = names.iter().map(String::as_str).collect();
                    sorted.sort_unstable();
                    assert_eq!(accept(&names), sorted == keys, "{names:?}");
                }
            }
            check(
                &["entries", "entryCount", "schema", "totalSha256", "version"],
                root_fields,
            );
            check(&["gid", "path", "sha256"], entry_fields);
        }

        #[test]
        fn structure_preserves_first_reply_and_consumes_only_the_rejected_frame() {
            let digest = "b".repeat(64);
            let gid = "D5/S0/Test/A";
            let frame = |kind: &str, names: &[&str]| {
                let names = names.iter().map(|name| hex(name)).collect::<Vec<_>>();
                format!("{kind}\t{}\n", names.join("\t"))
            };
            let good = [
                frame("archive", &["", "manifest.json", "\t\n"]),
                frame(
                    "root",
                    &["entries", "entryCount", "schema", "totalSha256", "version"],
                ),
                frame("schema", &["trureturing.scribe.resource-pack"]),
                "version\t3\n".into(),
                frame("fields", &["sha256", "path", "gid"]),
                format!(
                    "rows\t1\t1\t{}\t{}\t{}\n",
                    hex(gid),
                    hex(&format!("{gid}.scribe.json")),
                    hex(&digest)
                ),
                frame("syntax", &[&digest]),
            ];
            let replies = [
                "ok archive\n",
                "ok root\n",
                "ok schema\n",
                "ok version\n",
                "ok fields\n",
                "ok rows\n",
                "ok syntax\n",
            ];
            for (index, bad, reason) in [
                (
                    0,
                    frame("archive", &["Manifest.json", "./manifest.json"]),
                    "missing\n",
                ),
                (0, frame("archive", &["a", "b", "b", "a"]), "path 2\n"),
                (
                    0,
                    frame("archive", &["manifest.json", "manifest.json"]),
                    "path 1\n",
                ),
                (
                    1,
                    frame("root", &["entries", "entryCount", "schema", "version"]),
                    "bad root\n",
                ),
                (
                    1,
                    frame(
                        "root",
                        &[
                            "entries",
                            "entryCount",
                            "schema",
                            "version",
                            "totalSha256",
                            "",
                        ],
                    ),
                    "bad root\n",
                ),
                (
                    1,
                    frame(
                        "root",
                        &["entries", "entryCount", "schema", "version", "version"],
                    ),
                    "bad root\n",
                ),
                (1, "root\t01\tFF\n".into(), ""),
                (
                    2,
                    frame("schema", &["trureturing.scribe.resource-pack\0"]),
                    "bad schema\n",
                ),
                (
                    2,
                    frame("schema", &["Trureturing.scribe.resource-pack"]),
                    "bad schema\n",
                ),
                (2, "schema\tABCD\n".into(), ""),
                (3, "version\t03\n".into(), "bad version\n"),
                (3, "version\t3\r\n".into(), "bad version\n"),
                (3, "version\t3\t4\n".into(), ""),
                (
                    4,
                    frame("fields", &["gid", "gid", "sha256"]),
                    "bad fields\n",
                ),
                (
                    4,
                    frame("fields", &["gid", "path", "sha256", "path"]),
                    "bad fields\n",
                ),
                (
                    4,
                    frame("fields", &["path", "gid", "sha256\n"]),
                    "bad fields\n",
                ),
                (4, frame("fields", &["path", "sha256"]), "bad fields\n"),
                (5, "rows\t0\n".into(), ""),
                (5, good[5].replacen("rows\t1", "rows\t0", 1), "count\n"),
                (
                    6,
                    frame("syntax", &[&digest.to_uppercase()]),
                    "bad syntax\n",
                ),
            ] {
                let data = format!("{}{bad}unexpected\n", good[..index].concat());
                let mut input = data.as_bytes();
                let mut reply = Vec::new();
                let err = verify(&mut input, &mut reply).unwrap_err();
                assert_eq!(err.0, 2);
                assert_eq!(
                    reply,
                    format!("{}{reason}", replies[..index].concat()).as_bytes(),
                    "{bad}"
                );
                assert_eq!(input, b"unexpected\n");
            }
            let data = good.concat();
            for n in 0..data.len() {
                assert!(verify(&mut &data.as_bytes()[..n], &mut Vec::new()).is_err());
            }
            let mut reply = Vec::new();
            assert_eq!(verify(&mut data.as_bytes(), &mut reply), Ok((1, digest)));
            assert_eq!(reply, replies.concat().as_bytes());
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
