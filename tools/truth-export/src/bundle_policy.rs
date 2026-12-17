#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[path = "../../../verification/bytes.rs"]
mod bytes;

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
