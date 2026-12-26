//! Stable multi-source breadth-first closure over direct consumers.
//! The returned vector doubles as the FIFO. Each row is scanned at most once.
//! Time O(V + E + seeds.len()), auxiliary space O(V).
//!
//! The proof trusts the Rust toolchain, Verus, its solver and vstd, including
//! slice and Vec contracts. It excludes allocation failure and graph construction.

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[cfg(verus_keep_ghost)]
verus! {
    pub open spec fn bounded(ids: Set<usize>, n: nat) -> bool {
        forall|v: usize| #[trigger] ids.contains(v) ==> v < n
    }

    pub open spec fn well_formed(g: Seq<Vec<usize>>, seeds: Seq<usize>) -> bool {
        bounded(seeds.to_set(), g.len()) &&
        forall|i: int| 0 <= i < g.len() ==> bounded(#[trigger] g[i]@.to_set(), g.len())
    }

    // Include even an invalid target in the closure obligation. An invalid
    // target reachable from a seed rules out every bounded closed set.
    pub open spec fn closed(g: Seq<Vec<usize>>, seeds: Seq<usize>, s: Set<usize>) -> bool {
        seeds.to_set().subset_of(s) &&
        forall|v: usize| v < g.len() && #[trigger] s.contains(v) ==>
            g[v as int]@.to_set().subset_of(s)
    }

    pub open spec fn minimal(g: Seq<Vec<usize>>, seeds: Seq<usize>, s: Set<usize>) -> bool {
        forall|t: Set<usize>| #[trigger] closed(g, seeds, t) ==> s.subset_of(t)
    }

    pub open spec fn append_new(q: Seq<usize>, ids: Seq<usize>) -> Seq<usize> {
        ids.fold_left(q, |a: Seq<usize>, v: usize| if a.contains(v) { a } else { a.push(v) })
    }

    // Read seeds first, then rows in FIFO order, keeping only first occurrences.
    pub open spec fn discoveries(
        g: Seq<Vec<usize>>, seeds: Seq<usize>, prefix: Seq<usize>,
    ) -> Seq<usize>
        recommends bounded(prefix.to_set(), g.len())
    {
        prefix.fold_left(append_new(Seq::empty(), seeds),
            |q: Seq<usize>, v: usize| append_new(q, g[v as int]@))
    }

    spec fn indexed(q: Seq<usize>, seen: Seq<bool>) -> bool {
        q.no_duplicates() && bounded(q.to_set(), seen.len()) &&
        forall|i: int| 0 <= i < seen.len() ==> #[trigger] seen[i] == q.contains(i as usize)
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok =>
    requires indexed(old(order)@, old(seen)@),
    ensures
        ok == bounded(ids@.to_set(), old(seen)@.len()),
        ok ==> seen@.len() == old(seen)@.len(),
        ok ==> indexed(order@, seen@),
        ok ==> order.len() <= seen.len(),
        ok ==> old(order)@.is_prefix_of(order@),
        ok ==> order@.to_set() == old(order)@.to_set().union(ids@.to_set()),
        ok ==> order@ == append_new(old(order)@, ids@),
))]
fn enqueue(ids: &[usize], seen: &mut Vec<bool>, order: &mut Vec<usize>) -> bool {
    let mut i = 0;
    while i < ids.len() {
        #[cfg(verus_keep_ghost_body)]
        invariant(verus_proof_expr!([
            i <= ids.len(), seen@.len() == old(seen)@.len(),
            indexed(order@, seen@), old(order)@.is_prefix_of(order@),
            order@.to_set() == old(order)@.to_set().union(ids@.take(i as int).to_set()),
            order@ == append_new(old(order)@, ids@.take(i as int)),
        ]));
        #[cfg(verus_keep_ghost_body)]
        decreases(verus_proof_expr!((ids.len() - i,)));
        let v = ids[i];
        if v >= seen.len() {
            #[cfg(verus_keep_ghost)]
            proof! { assert(ids@.to_set().contains(v)); }
            return false;
        }
        #[cfg(verus_keep_ghost)]
        proof! {
            let before = ids@.take(i as int);
            ids@.lemma_take_succ_push(i as int);
            before.lemma_push_to_set_commute(v);
            assert(before.push(v).drop_last() =~= before);
            assert(before.push(v).last() == v);
            assert(append_new(old(order)@, before.push(v)) ==
                if order@.contains(v) { order@ } else { order@.push(v) });
        }
        if !seen[v] {
            #[cfg(verus_keep_ghost)]
            proof! {
                order@.lemma_push_to_set_commute(v);
                broadcast use vstd::seq_lib::lemma_seq_contains_after_push;
                assert(indexed(order@.push(v), seen@.update(v as int, true)));
            }
            seen[v] = true;
            order.push(v);
        }
        i += 1;
    }
    #[cfg(verus_keep_ghost)]
    proof! {
        ids@.lemma_take_len();
        order@.unique_seq_to_set();
        vstd::set_lib::range_set_properties(0usize, seen.len());
        vstd::set_lib::lemma_len_subset(order@.to_set(), Set::range(0usize, seen.len()));
        assert forall|v: usize| #[trigger] ids@.to_set().contains(v) implies v < seen.len() by {
            assert(order@.to_set().contains(v));
        }
    }
    true
}

/// Starts with the distinct seeds in input order. Each dequeued module `m`
/// contributes its unseen direct consumers in the order of `consumers[m]`.
/// Returns `None` for an invalid seed or a bad ID in any reached row.
#[cfg_attr(verus_keep_ghost, verus_spec(result =>
    ensures
        well_formed(consumers@, seeds@) ==> result.is_some(),
        match result {
            None => forall|s: Set<usize>| #[trigger] closed(consumers@, seeds@, s)
                ==> !bounded(s, consumers@.len()),
            Some(q) => q@.no_duplicates() && q.len() <= consumers.len()
                && bounded(q@.to_set(), consumers@.len())
                && closed(consumers@, seeds@, q@.to_set())
                && minimal(consumers@, seeds@, q@.to_set())
                && q@ == discoveries(consumers@, seeds@, q@),
        },
))]
pub(crate) fn reachable(consumers: &[Vec<usize>], seeds: &[usize]) -> Option<Vec<usize>> {
    let mut seen = vec![false; consumers.len()];
    let mut order = Vec::new();
    if !enqueue(seeds, &mut seen, &mut order) {
        return None;
    }
    // Every row before head has been scanned. The suffix is the pending FIFO.
    let mut head = 0;
    while head < order.len() {
        #[cfg(verus_keep_ghost_body)]
        invariant(verus_proof_expr!([
            head <= order.len() <= consumers.len(),
            seen.len() == consumers.len(), indexed(order@, seen@),
            seeds@.to_set().subset_of(order@.to_set()),
            minimal(consumers@, seeds@, order@.to_set()),
            order@ == discoveries(consumers@, seeds@, order@.take(head as int)),
            forall|j: int| 0 <= j < head ==>
                consumers@[#[trigger] order@[j] as int]@.to_set().subset_of(order@.to_set()),
        ]));
        #[cfg(verus_keep_ghost_body)]
        decreases(verus_proof_expr!((consumers.len() - head,)));
        let v = order[head];
        #[cfg(verus_keep_ghost)]
        proof! { assert(order@.to_set().contains(v)); }
        #[cfg(verus_keep_ghost)]
        proof_decl! { let ghost prior = order@; }
        if !enqueue(&consumers[v], &mut seen, &mut order) {
            return None;
        }
        #[cfg(verus_keep_ghost)]
        proof! {
            let k = head as int;
            let prefix = prior.take(k);
            assert(order@.take(k + 1) =~= prefix.push(v));
            assert(prefix.push(v).drop_last() =~= prefix);
            assert(prefix.push(v).last() == v);
            assert(discoveries(consumers@, seeds@, prefix.push(v)) ==
                append_new(prior, consumers@[v as int]@));
            assert forall|j: int| 0 <= j < k + 1 implies
                consumers@[#[trigger] order@[j] as int]@.to_set().subset_of(order@.to_set()) by {
                assert(order@[j] == prior[j]);
            }
        }
        head += 1;
    }
    #[cfg(verus_keep_ghost)]
    proof! { order@.lemma_take_len(); }
    Some(order)
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::reachable;

    #[test]
    fn rejects_invalid_seeds_even_after_all_nodes_are_seen() {
        assert_eq!(reachable(&[], &[0]), None);
        assert_eq!(reachable(&[vec![]], &[0, 0, 1]), None);
        assert_eq!(reachable(&[vec![]], &[usize::MAX]), None);
    }

    #[test]
    fn rejects_invalid_edges_even_after_a_cycle() {
        let graph = [vec![2], vec![usize::MAX], vec![0, 2, 3]];
        assert_eq!(reachable(&graph, &[0]), None);
        assert_eq!(reachable(&graph, &[1]), None);
        assert_eq!(reachable(&[vec![0, 1]], &[0]), None);
    }

    #[test]
    fn ignores_unreachable_rows() {
        assert_eq!(
            reachable(&[vec![1], vec![0], vec![3]], &[0]),
            Some(vec![0, 1])
        );
    }

    #[test]
    fn no_seeds_reach_nothing() {
        assert_eq!(reachable(&[], &[]), Some(vec![]));
        assert_eq!(reachable(&[vec![1]], &[]), Some(vec![]));
    }

    #[test]
    fn preserves_seed_order_then_fifo_and_edge_order() {
        let graph = [
            vec![3, 0, 4, 4],
            vec![6, 2],
            vec![5, 1, 5, 0],
            vec![7, 8],
            vec![8],
            vec![9, 6, 2],
            vec![0],
            vec![],
            vec![7],
            vec![9],
            vec![10],
        ];
        assert_eq!(
            reachable(&graph, &[2, 2, 0, 2]),
            Some(vec![2, 0, 5, 1, 3, 4, 9, 6, 7, 8])
        );
        assert_eq!(
            reachable(&graph, &[0, 2]),
            Some(vec![0, 2, 3, 4, 5, 1, 7, 8, 9, 6])
        );
    }

    #[test]
    fn follows_the_last_pending_row_without_following_reverse_edges() {
        let graph = [vec![3], vec![0], vec![1], vec![4], vec![]];
        assert_eq!(reachable(&graph, &[1]), Some(vec![1, 0, 3, 4]));
    }

    #[test]
    fn repeated_seeds_and_self_edges_enqueue_once() {
        assert_eq!(reachable(&[vec![0, 0]], &[0; 1024]), Some(vec![0]));
    }
}
