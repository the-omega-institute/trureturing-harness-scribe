#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

mod bytes;
use bytes::same;

// Both the publication coordinates and the SHA-covered snapshot must identify
// the same revision as the release manifest.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (commit@ == source@ && tree@ == revision_tree@),
))]
pub fn revision(commit: &[u8], tree: &[u8], source: &[u8], revision_tree: &[u8]) -> bool {
    same(commit, source) && same(tree, revision_tree)
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (membership && evidence && markers && pairs && graph@ == graph_digest@
        && declarations@ == export_digest@ && report@ == report_digest@),
))]
pub fn coherent(
    membership: bool,
    evidence: bool,
    markers: bool,
    pairs: bool,
    graph: &[u8],
    graph_digest: &[u8],
    declarations: &[u8],
    export_digest: &[u8],
    report: &[u8],
    report_digest: &[u8],
) -> bool {
    membership
        && evidence
        && markers
        && pairs
        && same(graph, graph_digest)
        && same(declarations, export_digest)
        && same(report, report_digest)
}
