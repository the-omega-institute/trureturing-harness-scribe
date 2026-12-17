#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[path = "../../../verification/bytes.rs"]
mod bytes;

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
    ok == (report@ == expected_report@ && graph@ == expected_graph@),
))]
pub fn matches_artifacts(
    report: &[u8],
    graph: &[u8],
    expected_report: &[u8],
    expected_graph: &[u8],
) -> bool {
    bytes::same(report, expected_report) && bytes::same(graph, expected_graph)
}
