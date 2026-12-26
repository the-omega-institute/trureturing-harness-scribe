#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[path = "../../../verification/bytes.rs"]
mod bytes;

#[cfg_attr(verus_keep_ghost, verus_spec(include => ensures
    include == (document && (!fragment || described)),
))]
pub fn document_reference(document: bool, fragment: bool, described: bool) -> bool {
    document && (!fragment || described)
}

#[cfg_attr(verus_keep_ghost, verus_spec(include => ensures
    include == (formal && resolved && (!described || matches)),
))]
pub fn truth_anchor(formal: bool, resolved: bool, described: bool, matches: bool) -> bool {
    formal && resolved && (!described || matches)
}

#[cfg_attr(verus_keep_ghost, verus_spec(choice => ensures
    (choice == 0) == known,
    (choice == 1) == (!known && managed),
    (choice == 2) == (!known && !managed),
))]
pub fn report_import(known: bool, managed: bool) -> u8 {
    if known {
        0
    } else if managed {
        1
    } else {
        2
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(depth => ensures
    (depth.is_none() == (upstream == u32::MAX)),
    depth.is_some() ==> (depth.unwrap() as int ==
        if upstream < current { current as int } else { upstream as int + 1 }),
))]
pub fn extend_depth(current: u32, upstream: u32) -> Option<u32> {
    if upstream == u32::MAX {
        None
    } else if upstream < current {
        Some(current)
    } else {
        Some(upstream + 1)
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(selected => ensures
    selected == (if generated { marker } else { original }),
))]
pub fn content_hash<'a>(generated: bool, marker: &'a [u8], original: &'a [u8]) -> &'a [u8] {
    if generated {
        marker
    } else {
        original
    }
}

// Historical rows are authoritative even when both optional arrays are absent.
#[cfg_attr(verus_keep_ghost, verus_spec(selected => ensures
    selected.0 == (if reused { previous_omega } else { measured_omega }),
    selected.1 == (if reused { previous_strict } else { measured_strict }),
))]
pub fn graph_markers(
    reused: bool,
    previous_omega: bool,
    previous_strict: bool,
    measured_omega: bool,
    measured_strict: bool,
) -> (bool, bool) {
    if reused {
        (previous_omega, previous_strict)
    } else {
        (measured_omega, measured_strict)
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(mode => ensures
    (mode == 0) == filemap,
    (mode == 1) == (!filemap && affected == 0),
    (mode == 2) == (!filemap && affected > 0),
))]
pub fn index_reuse(filemap: bool, affected: usize) -> u8 {
    if filemap {
        0
    } else if affected == 0 {
        1
    } else {
        2
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (!blank && !embedded_lf && !cr),
))]
pub fn valid_toolchain(blank: bool, embedded_lf: bool, cr: bool) -> bool {
    !blank && !embedded_lf && !cr
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (matches == 1 && nonblank_revision),
))]
pub fn unique_mathlib(matches: usize, nonblank_revision: bool) -> bool {
    matches == 1 && nonblank_revision
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (commit@ == expected_commit@ && tree@ == expected_tree@ &&
           producer@ == expected_producer@),
))]
pub fn matches_source(
    commit: &[u8],
    tree: &[u8],
    producer: &[u8],
    expected_commit: &[u8],
    expected_tree: &[u8],
    expected_producer: &[u8],
) -> bool {
    bytes::same(commit, expected_commit)
        && bytes::same(tree, expected_tree)
        && bytes::same(producer, expected_producer)
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (report@ == expected_report@ && graph@ == expected_graph@ &&
           export@ == expected_export@),
))]
pub fn matches_artifacts(
    report: &[u8],
    graph: &[u8],
    export: &[u8],
    expected_report: &[u8],
    expected_graph: &[u8],
    expected_export: &[u8],
) -> bool {
    bytes::same(report, expected_report)
        && bytes::same(graph, expected_graph)
        && bytes::same(export, expected_export)
}
