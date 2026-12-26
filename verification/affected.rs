//! Selection of reverse dependents. Only an existing source can be the
//! consumer of an import. An absent seed can still have consumers.
use crate::bytes::same;
#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

#[derive(Clone, Copy)]
enum Kind {
    Absent,
    Report,
    Program,
}
use Kind::*;

#[cfg(verus_keep_ghost)]
verus! {
    spec fn at(path: Seq<u8>, name: Seq<u8>, end: bool) -> bool {
        name.len() <= path.len() &&
        forall|i: int| 0 <= i < name.len() ==>
            path[if end { path.len() - name.len() + i } else { i }] == #[trigger] name[i]
    }

    spec fn report(path: Seq<u8>) -> bool {
        path == "Trureturing.lean".spec_bytes() ||
        (at(path, ".lean".spec_bytes(), true) && (at(path, "D5/".spec_bytes(), false)
            || at(path, "Reg/".spec_bytes(), false)))
    }

    spec fn program(path: Seq<u8>) -> bool {
        at(path, ".lean".spec_bytes(), true) && !at(path, "/lakefile.lean".spec_bytes(), true)
            && (at(path, "src/".spec_bytes(), false)
                || at(path, "tools/lean-inspector/".spec_bytes(), false)
                || at(path, "tools/lean-inspector-interface/".spec_bytes(), false))
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures ok == at(path@, name@, end)))]
fn path_matches(path: &[u8], name: &[u8], end: bool) -> bool {
    if path.len() < name.len() {
        return false;
    }
    let offset = if end { path.len() - name.len() } else { 0 };
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant
            i <= name.len() <= path.len(),
            offset == if end { path.len() - name.len() } else { 0 },
            forall|j: int| 0 <= j < i ==> path@[offset + j] == #[trigger] name@[j],
        decreases name.len() - i,
    ))]
    while i < name.len() {
        if path[offset + i] != name[i] {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(kind => ensures
    kind == if report(path@) { Report } else if program(path@) { Program } else { Absent },
))]
fn source_kind(path: &[u8]) -> Kind {
    if same(path, "Trureturing.lean".as_bytes()) {
        return Report;
    }
    if !path_matches(path, ".lean".as_bytes(), true) {
        return Absent;
    }
    if path_matches(path, "D5/".as_bytes(), false) || path_matches(path, "Reg/".as_bytes(), false) {
        Report
    } else if !path_matches(path, "/lakefile.lean".as_bytes(), true)
        && (path_matches(path, "src/".as_bytes(), false)
            || path_matches(path, "tools/lean-inspector/".as_bytes(), false)
            || path_matches(path, "tools/lean-inspector-interface/".as_bytes(), false))
    {
        Program
    } else {
        Absent
    }
}

// The ordinal ID is private to this invocation. Only the initial seeds
// need frozen-state observations. Each later node owns a source row.
#[cfg_attr(verus_keep_ghost, verus_spec(code => ensures
    code == match kind { Report => 1u8, Program => 2u8, Absent => if frozen { 3u8 } else { 0u8 } },
))]
fn disposition(kind: Kind, frozen: bool) -> u8 {
    match kind {
        Report => 1,
        Program => 2,
        Absent if frozen => 3,
        Absent => 0,
    }
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn decision(k: Kind, frozen: bool) -> u8 {
        match k { Report => 1u8, Program => 2u8, Absent => if frozen { 3u8 } else { 0u8 } }
    }

    spec fn status(sources: Seq<Kind>, frozen: Seq<u8>, v: usize) -> u8
        recommends v < sources.len()
    {
        decision(sources[v as int], v < frozen.len() && frozen[v as int] == 1)
    }
}

enum Selection {
    Complete(Vec<u8>),
    Missing(usize),
}

// One byte per ID. The extra leading byte distinguishes a complete
// selection from a missing frozen module and its ID.
#[cfg_attr(verus_keep_ghost, verus_spec(result =>
    requires
        sources.len() < usize::MAX,
        crate::closure::bounded(order@.to_set(), sources@.len()),
    ensures match result {
        Selection::Complete(reply) =>
            reply.len() == sources.len() + 1 && reply@[0] == 0 &&
            (forall|v: usize| v < sources.len() ==>
                #[trigger] reply@[1 + v] == (if order@.contains(v) {status(sources@, frozen@, v)} else {0u8})
                && reply@[1 + v] <= 2),
        Selection::Missing(id) => id < frozen.len() && id < sources.len()
            && sources@[id as int] == Absent && frozen@[id as int] == 1
            && exists|j:int| 0 <= j < order.len() && #[trigger] order@[j] == id
                && forall|k:int| 0 <= k < j ==> status(sources@, frozen@, #[trigger] order@[k]) != 3,
    },
))]
fn select(sources: &[Kind], frozen: &[u8], order: &[usize]) -> Selection {
    let mut reply = vec![0u8; sources.len() + 1];
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant
            crate::closure::bounded(order@.to_set(), sources@.len()),
            i <= order.len(),
            reply.len() == sources.len() + 1,
            reply@[0] == 0,
            forall|k: int| 0 <= k < i ==> status(sources@, frozen@, #[trigger] order@[k]) != 3,
            forall|v: usize| v < sources.len() ==>
                #[trigger] reply@[1 + v] == (if order@.take(i as int).contains(v) {status(sources@, frozen@, v)} else {0u8})
                && reply@[1 + v] <= 2,
        decreases order.len() - i,
    ))]
    while i < order.len() {
        let id = order[i];
        #[cfg(verus_keep_ghost)]
        proof! { assert(order@.to_set().contains(id)); }
        let code = disposition(sources[id], id < frozen.len() && frozen[id] == 1);
        if code == 3 {
            #[cfg(verus_keep_ghost)]
            proof! {
                assert(exists|j:int| 0 <= j < order.len() && #[trigger] order@[j] == id
                    && forall|k:int| 0 <= k < j ==> status(sources@, frozen@, #[trigger] order@[k]) != 3) by {
                    assert(order@[i as int] == id);
                }
            }
            return Selection::Missing(id);
        }
        #[cfg(verus_keep_ghost)]
        proof! {
            order@.lemma_take_succ_push(i as int);
            broadcast use vstd::seq_lib::lemma_seq_contains_after_push;
            assert forall|v: usize| v < sources.len() implies
                #[trigger] reply@.update(1 + id,code)[1 + v] ==
                    (if order@.take(i as int + 1).contains(v) {status(sources@,frozen@,v)} else {0u8})
                && reply@.update(1 + id,code)[1 + v] <= 2 by {
                assert(order@.take(i as int).push(id).contains(v)
                    == (v == id || order@.take(i as int).contains(v)));
            }
        }
        reply[1 + id] = code;
        i += 1;
    }
    #[cfg(verus_keep_ghost)]
    proof! { order@.lemma_take_len(); }
    Selection::Complete(reply)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn word(input: &mut &[u8]) -> Result<usize, &'static str> {
    let (raw, rest) = input
        .split_first_chunk::<4>()
        .ok_or("missing graph field")?;
    *input = rest;
    Ok(u32::from_le_bytes(*raw) as usize)
}

// Every vertex is either a seed, a source or an observed dependency.
// Check counts against actual bytes before allocating from untrusted lengths.
#[cfg_attr(verus_keep_ghost, verifier::external)]
pub(crate) fn plan(mut input: &[u8]) -> Result<Vec<u8>, &'static str> {
    let count = word(&mut input)?;
    let seeds = word(&mut input)?;
    let rows = word(&mut input)?;
    if seeds == 0 || seeds > count || rows > count || count > i32::MAX as usize {
        return Err("invalid graph counts");
    }
    let frozen = input
        .split_off(..seeds)
        .ok_or("missing frozen observations")?;
    if frozen.iter().any(|&b| b > 1) || count - seeds > input.len() / 4 || rows > input.len() / 12 {
        return Err("invalid graph observations");
    }
    let mut consumers = vec![Vec::new(); count];
    let mut sources = vec![Absent; count];
    for _ in 0..rows {
        let id = word(&mut input)?;
        let length = word(&mut input)?;
        let path = input.split_off(..length).ok_or("missing source path")?;
        let slot = sources.get_mut(id).ok_or("unknown source ID")?;
        if !matches!(slot, Absent) {
            return Err("duplicate Lean module");
        }
        *slot = source_kind(path);
        if matches!(slot, Absent) {
            return Err("unrecognized Lean source");
        }
        let edges = word(&mut input)?;
        for _ in 0..edges {
            let dependency = word(&mut input)?;
            consumers
                .get_mut(dependency)
                .ok_or("unknown import ID")?
                .push(id);
        }
    }
    if !input.is_empty()
        || (seeds..count).any(|i| matches!(sources[i], Absent) && consumers[i].is_empty())
    {
        return Err("inconsistent graph inventory");
    }

    let start: Vec<_> = (0..seeds).collect();
    let reached = crate::closure::reachable(&consumers, &start).ok_or("invalid import graph")?;
    match select(&sources, frozen, &reached) {
        Selection::Complete(reply) => Ok(reply),
        Selection::Missing(id) => {
            let mut error = vec![3];
            error.extend_from_slice(&(id as u32).to_le_bytes());
            Ok(error)
        }
    }
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::*;

    fn request(n: u32, frozen: &[u8], rows: &[(u32, &str, &[u32])]) -> Vec<u8> {
        let mut frame: Vec<u8> = [n, frozen.len() as u32, rows.len() as u32]
            .into_iter()
            .flat_map(u32::to_le_bytes)
            .collect();
        frame.extend_from_slice(frozen);
        for &(id, path, ids) in rows {
            frame.extend_from_slice(&id.to_le_bytes());
            frame.extend_from_slice(&(path.len() as u32).to_le_bytes());
            frame.extend_from_slice(path.as_bytes());
            frame.extend_from_slice(&(ids.len() as u32).to_le_bytes());
            for &edge in ids {
                frame.extend_from_slice(&edge.to_le_bytes());
            }
        }
        frame
    }

    #[test]
    fn a_deleted_source_can_reach_both_kinds_of_consumer() {
        let rows: &[(u32, &str, &[u32])] = &[
            (2, "D5/A.lean", &[0, 1, 3]),
            (1, "Reg/D5/A.lean", &[2, 2]),
            (3, "tools/lean-inspector/Read.lean", &[2]),
            (4, "src/Cold.lean", &[4]),
            (5, "Trureturing.lean", &[1]),
            (6, "tools/lean-inspector-interface/One.lean", &[3]),
            (7, "src/Check.lean", &[0]),
        ];
        assert_eq!(
            plan(&request(8, &[0], rows)).unwrap(),
            [0, 0, 1, 1, 2, 0, 1, 2, 2]
        );
        assert_eq!(plan(&request(8, &[1], rows)).unwrap(), [3, 0, 0, 0, 0]);
    }

    #[test]
    fn frozen_only_rejects_missing_sources_in_seed_order() {
        let rows: &[(u32, &str, &[u32])] = &[(0, "D5/lakefile.lean", &[])];
        assert_eq!(
            plan(&request(3, &[1, 1, 1], rows)).unwrap(),
            [3, 1, 0, 0, 0]
        );
        assert_eq!(plan(&request(3, &[1, 0, 0], rows)).unwrap(), [0, 1, 0, 0]);
    }

    #[test]
    fn reject_incomplete_and_inconsistent_facts() {
        let row = (1, "src/R.lean", &[0u32][..]);
        let bytes = request(2, &[0], &[row]);
        for end in 0..bytes.len() {
            assert!(plan(&bytes[..end]).is_err());
        }
        assert!(plan(&[bytes, vec![0]].concat()).is_err());
        assert!(plan(&request(2, &[0], &[row, row])).is_err());
        assert!(plan(&request(1, &[0], &[row])).is_err());
        assert!(plan(&request(2, &[2], &[row])).is_err());
        assert!(plan(&request(2, &[], &[row])).is_err());
        assert!(plan(&request(3, &[0], &[row])).is_err());
        assert!(plan(&request(u32::MAX, &[0], &[])).is_err());
        assert!(plan(&request(1, &[0], &[(0, "Reg/X.lean", &[1])])).is_err());
        for path in [
            "d5/A.lean",
            "xD5/A.lean",
            "Trureturing.leanx",
            "src/lakefile.lean",
            "tools/lean-inspector/lakefile.lean",
            "D5/A.LEAN",
            "D5/a.lean.json",
        ] {
            assert!(plan(&request(1, &[0], &[(0, path, &[])])).is_err());
        }
    }
}
