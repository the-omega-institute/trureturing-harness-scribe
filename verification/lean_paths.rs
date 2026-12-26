//! Lean path manifests use .NET ordinal order over the original UTF-16 units.
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[derive(Clone, Copy)]
pub(crate) struct Span {
    pub(crate) start: usize,
    pub(crate) end: usize,
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn whitespace(c: u16) -> bool {
        9 <= c <= 13 || c == 32 || c == 133 || c == 160 || c == 5760
            || 8192 <= c <= 8202 || c == 8232 || c == 8233 || c == 8239
            || c == 8287 || c == 12288
    }

    pub(crate) open spec fn valid(s: Seq<u16>, p: Span) -> bool {
        p.start < p.end <= s.len()
    }

    pub(crate) open spec fn bounded(s: Seq<u16>, ps: Seq<Span>) -> bool {
        forall|i: int| 0 <= i < ps.len() ==> valid(s, #[trigger] ps[i])
    }

    spec fn finish(ps: Seq<Span>, p: Span) -> Seq<Span> {
        if p.start < p.end { ps.push(p) } else { ps }
    }

    // Completed fields and the extent from the first through the last
    // non-whitespace unit in the unfinished field of a prefix.
    spec fn prefix(s: Seq<u16>, n: nat) -> (Seq<Span>, Span)
        decreases n
    {
        let empty = Span { start: 0, end: 0 };
        if n == 0 { (Seq::empty(), empty) } else {
            let (ps, p) = prefix(s, (n - 1) as nat);
            let c = s[n - 1];
            if c == 0 { (finish(ps, p), empty) }
            else if whitespace(c) { (ps, p) }
            else {
                (ps, Span { start: if p.start < p.end { p.start } else { (n - 1) as usize },
                            end: n as usize })
            }
        }
    }

    pub(crate) closed spec fn manifest(s: Seq<u16>) -> Seq<Span> {
        let (ps, p) = prefix(s, s.len());
        finish(ps, p)
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(yes => ensures yes == whitespace(c)))]
fn white(c: u16) -> bool {
    matches!(c, 9..=13 | 32 | 133 | 160 | 5760 | 8192..=8202 | 8232 | 8233 | 8239 | 8287 | 12288)
}

#[cfg_attr(verus_keep_ghost, verus_spec(ps => ensures
    ps@ == manifest(s@), bounded(s@, ps@),
))]
fn fields(s: &[u16]) -> Vec<Span> {
    let mut paths = Vec::new();
    let empty = Span { start: 0, end: 0 };
    let mut p = empty;
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant empty.start == 0, empty.end == 0, i <= s.len(), p.start <= p.end <= i, bounded(s@, paths@),
            (paths@, p) == prefix(s@, i as nat),
        decreases s.len() - i,
    ))]
    while i < s.len() {
        #[cfg(verus_keep_ghost)]
        proof! { reveal_with_fuel(prefix, 2); }
        if s[i] == 0 {
            if p.start != p.end {
                paths.push(p);
            }
            p = empty;
        } else if !white(s[i]) {
            if p.start == p.end {
                p.start = i;
            }
            p.end = i + 1;
        }
        i += 1;
    }
    if p.start != p.end {
        paths.push(p);
    }
    paths
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn key(s: Seq<u16>, p: Span) -> Seq<u16> {
        s.subrange(p.start as int, p.end as int)
    }

    spec fn less(a: Seq<u16>, b: Seq<u16>) -> bool {
        exists|i: int| #[trigger] earlier(a, b, i)
    }

    spec fn earlier(a: Seq<u16>, b: Seq<u16>, i: int) -> bool {
        0 <= i <= a.len() && i < b.len()
            && (forall|j: int| 0 <= j < i ==> #[trigger] a[j] == b[j])
            && (i == a.len() || a[i] < b[i])
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(order =>
    requires valid(s@, a), valid(s@, b),
    ensures
        order < 0 ==> less(key(s@, a), key(s@, b)),
        order == 0 ==> key(s@, a) == key(s@, b),
        order > 0 ==> less(key(s@, b), key(s@, a)),
))]
fn compare(s: &[u16], a: Span, b: Span) -> i8 {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant valid(s@, a), valid(s@, b), a.start + i <= a.end, b.start + i <= b.end,
            forall|j: int| 0 <= j < i ==> #[trigger] key(s@, a)[j] == key(s@, b)[j],
        decreases a.end - a.start - i,
    ))]
    while a.start + i < a.end && b.start + i < b.end {
        let x = s[a.start + i];
        let y = s[b.start + i];
        if x < y {
            #[cfg(verus_keep_ghost)]
            proof! { assert(earlier(key(s@, a), key(s@, b), i as int)); }
            return -1;
        }
        if x > y {
            #[cfg(verus_keep_ghost)]
            proof! { assert(earlier(key(s@, b), key(s@, a), i as int)); }
            return 1;
        }
        i += 1;
    }
    if a.start + i < a.end {
        #[cfg(verus_keep_ghost)]
        proof! { assert(earlier(key(s@, b), key(s@, a), i as int)); }
        1
    } else if b.start + i < b.end {
        #[cfg(verus_keep_ghost)]
        proof! { assert(earlier(key(s@, a), key(s@, b), i as int)); }
        -1
    } else {
        #[cfg(verus_keep_ghost)]
        proof! { assert(key(s@, a) =~= key(s@, b)); }
        0
    }
}

#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) closed spec fn sorted(s: Seq<u16>, ps: Seq<Span>) -> bool {
        bounded(s, ps) && forall|i: int| 0 < i < ps.len() ==>
            less(key(s, ps[i - 1]), key(s, #[trigger] ps[i]))
    }

    pub(crate) closed spec fn keys(s: Seq<u16>, ps: Seq<Span>) -> Set<Seq<u16>> {
        ps.map_values(|p: Span| key(s, p)).to_set()
    }

    proof fn join(s: Seq<u16>, a: Seq<Span>, b: Seq<Span>)
        ensures keys(s, a + b) == keys(s, a).union(keys(s, b))
    {
        let f = |p: Span| key(s, p);
        assert((a + b).map_values(f) =~= a.map_values(f) + b.map_values(f)) by {
            assert forall|i: int| 0 <= i < (a+b).len() implies
                #[trigger] (a+b).map_values(f)[i] == (a.map_values(f) + b.map_values(f))[i] by {
                if i >= a.len() { assert((a+b)[i] == b[i - a.len()]); }
            }
        }
        broadcast use vstd::seq_lib::lemma_seq_concat_contains_all_elements;
        assert(keys(s, a + b) =~= keys(s, a).union(keys(s, b)));
    }

    proof fn extend(s: Seq<u16>, a: Seq<Span>, i: int)
        requires 0 <= i < a.len()
        ensures keys(s, a.take(i + 1)) == keys(s, a.take(i)).insert(key(s, a[i]))
    {
        assert(a.take(i + 1) =~= a.take(i) + seq![a[i]]);
        join(s, a.take(i), seq![a[i]]);
        assert(seq![a[i]].map_values(|p: Span| key(s, p)) =~= seq![key(s, a[i])]);
        broadcast use vstd::seq_lib::lemma_seq_contains_after_push;
        broadcast use vstd::seq_lib::lemma_seq_empty_contains_nothing;
        assert(seq![key(s, a[i])].to_set() =~= Set::empty().insert(key(s, a[i])));
        assert(keys(s, a.take(i)).union(keys(s, seq![a[i]]))
            =~= keys(s, a.take(i)).insert(key(s, a[i])));
    }

    spec fn ahead(s: Seq<u16>, ps: Seq<Span>, a: Seq<Span>, i: int) -> bool {
        ps.len() > 0 && i < a.len() ==> less(key(s, ps.last()), key(s, a[i]))
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ps =>
    requires sorted(s@, a@), sorted(s@, b@),
    ensures sorted(s@, ps@), keys(s@, ps@) == keys(s@, a@).union(keys(s@, b@)),
))]
fn merge(s: &[u16], a: &[Span], b: &[Span]) -> Vec<Span> {
    let mut paths = Vec::new();
    let mut i = 0;
    let mut j = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant
            sorted(s@, a@), sorted(s@, b@), sorted(s@, paths@),
            i <= a.len(), j <= b.len(),
            ahead(s@, paths@, a@, i as int), ahead(s@, paths@, b@, j as int),
            keys(s@, paths@) == keys(s@, a@.take(i as int)).union(keys(s@, b@.take(j as int))),
        decreases a.len() - i + b.len() - j,
    ))]
    while i < a.len() || j < b.len() {
        let order = if i == a.len() {
            1
        } else if j == b.len() {
            -1
        } else {
            compare(s, a[i], b[j])
        };
        let next = if order <= 0 { a[i] } else { b[j] };
        #[cfg(verus_keep_ghost)]
        proof! {
            if order <= 0 { extend(s@, a@, i as int); }
            if order >= 0 { extend(s@, b@, j as int); }
            let p = paths@.push(next);
            extend(s@, p, paths@.len() as int);
            assert(p.take(paths@.len() as int) =~= paths@);
            assert(p.take(p.len() as int) =~= p);
        }
        paths.push(next);
        if order <= 0 {
            i += 1;
        }
        if order >= 0 {
            j += 1;
        }
    }
    #[cfg(verus_keep_ghost)]
    proof! {
        assert(a@.take(i as int) =~= a@);
        assert(b@.take(j as int) =~= b@);
    }
    paths
}

#[cfg_attr(verus_keep_ghost, verus_spec(ps =>
    requires bounded(s@, input@),
    ensures sorted(s@, ps@), keys(s@, ps@) == keys(s@, input@),
    decreases input.len(),
))]
fn sort_unique(s: &[u16], input: &[Span]) -> Vec<Span> {
    if input.len() <= 1 {
        let mut one = Vec::new();
        if !input.is_empty() {
            one.push(input[0]);
        }
        #[cfg(verus_keep_ghost)]
        proof! { assert(one@ =~= input@); }
        return one;
    }
    let (left, right) = input.split_at(input.len() / 2);
    #[cfg(verus_keep_ghost)]
    proof! {
        assert(left@ + right@ =~= input@);
        join(s@, left@, right@);
    }
    let a = sort_unique(s, left);
    let b = sort_unique(s, right);
    merge(s, a.as_slice(), b.as_slice())
}

#[cfg_attr(verus_keep_ghost, verus_spec(ps => ensures
    bounded(s@, ps@), sorted(s@, ps@), keys(s@, ps@) == keys(s@, manifest(s@)),
))]
pub(crate) fn select(s: &[u16]) -> Vec<Span> {
    let paths = fields(s);
    sort_unique(s, paths.as_slice())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn normalized(input: &[u16]) -> Vec<&[u16]> {
        select(input)
            .into_iter()
            .map(|p| &input[p.start..p.end])
            .collect()
    }

    #[test]
    fn removes_only_empty_fields_and_edge_whitespace() {
        let input = "\0  \0\t./a\\b  c \n\0./a\\b  c\0A\0a\0A.\0a\0\0";
        let units: Vec<_> = input.encode_utf16().collect();
        let paths: Vec<_> = normalized(&units)
            .into_iter()
            .map(|path| String::from_utf16(path).unwrap())
            .collect();
        assert_eq!(paths, ["./a\\b  c", "A", "A.", "a"]);
        assert!(normalized(&[]).is_empty());
        assert!(normalized(&[0, 9, 10, 0, 32]).is_empty());
    }

    #[test]
    fn ordinal_order_includes_prefixes_and_isolated_surrogates() {
        let units = [
            0xe000, 0, 0xd800, 0xdc00, 0, 0xd800, 0, 0xd800, 0xdc00, 0, 0x61,
        ];
        assert_eq!(
            normalized(&units),
            [&units[10..], &units[5..6], &units[2..4], &units[..1]]
        );
    }

    #[test]
    fn trims_every_unicode_white_space_unit_but_keeps_bom_and_zero_width_space() {
        for unit in 1..=u16::MAX {
            let trims = char::from_u32(unit.into()).is_some_and(char::is_whitespace);
            let input = [unit, 65, unit];
            let expected = if trims { &input[1..2] } else { &input[..] };
            assert_eq!(normalized(&input), [expected], "U+{unit:04X}");
        }
    }
}
