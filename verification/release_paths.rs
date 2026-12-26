//! The affected planner keeps the explicit list even when an archive replaces tool paths.
#[cfg(verus_keep_ghost)]
use crate::lean_paths::{bounded, keys, manifest, sorted, valid};
use crate::lean_paths::{select, Span};
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;
#[cfg(verus_keep_ghost)]
use vstd::string::StringSliceAdditionalSpecFns;

pub(crate) enum Route {
    Direct,
    MissingBase,
    // Index into the retained prefix, before appending the archive changes.
    Expand { retained: Vec<usize>, pin: usize },
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn matches_path(s: Seq<u16>, p: Span, name: Seq<u8>, exact: bool) -> bool {
        name.len() <= p.end - p.start && (!exact || name.len() == p.end - p.start)
            && forall|i: int| 0 <= i < name.len() ==> s[p.start + i] == #[trigger] name[i] as u16
    }

    spec fn is_pin(s: Seq<u16>, p: Span) -> bool {
        matches_path(s, p, "Meta/tools-release.json".spec_bytes(), true)
    }

    spec fn is_tool(s: Seq<u16>, p: Span) -> bool {
        matches_path(s, p, "tools/".spec_bytes(), false)
    }

    spec fn has_pin(s: Seq<u16>, ps: Seq<Span>) -> bool {
        exists|i: int| 0 <= i < ps.len() && is_pin(s, #[trigger] ps[i])
    }

    spec fn keep(s: Seq<u16>, ps: Seq<Span>, n: nat) -> Seq<usize>
        decreases n
    {
        if n == 0 { Seq::empty() } else {
            let prior = keep(s, ps, (n - 1) as nat);
            if is_tool(s, ps[n - 1]) { prior } else { prior.push((n - 1) as usize) }
        }
    }

    pub(crate) closed spec fn routes(s: Seq<u16>, ps: Seq<Span>, base: bool, r: Route) -> bool {
        match r {
            Route::Direct => !has_pin(s, ps),
            Route::MissingBase => has_pin(s, ps) && !base,
            Route::Expand { retained, pin } =>
                base && has_pin(s, ps) && retained@ == keep(s, ps, ps.len())
                && pin < retained.len() && retained@[pin as int] < ps.len()
                && is_pin(s, ps[retained@[pin as int] as int]),
        }
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(yes =>
    requires valid(s@, p),
    ensures yes == matches_path(s@, p, name@, exact),
))]
fn matches_path_units(s: &[u16], p: Span, name: &[u8], exact: bool) -> bool {
    let length = p.end - p.start;
    if length < name.len() || (exact && length != name.len()) {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant valid(s@, p), i <= name.len() <= p.end - p.start,
            forall|j: int| 0 <= j < i ==> #[trigger] s@[p.start + j] == name@[j] as u16,
        decreases name.len() - i,
    ))]
    while i < name.len() {
        if s[p.start + i] != name[i] as u16 {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(route =>
    requires bounded(s@, paths@),
    ensures routes(s@, paths@, base, route),
))]
fn decide(s: &[u16], paths: &[Span], base: bool) -> Route {
    let mut lock = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant bounded(s@, paths@), lock <= paths.len(),
            forall|j: int| 0 <= j < lock ==> !is_pin(s@, #[trigger] paths@[j]),
        ensures lock <= paths.len(), lock < paths.len() ==> is_pin(s@, paths@[lock as int]),
            forall|j: int| 0 <= j < lock ==> !is_pin(s@, #[trigger] paths@[j]),
        decreases paths.len() - lock,
    ))]
    while lock < paths.len() {
        if matches_path_units(s, paths[lock], "Meta/tools-release.json".as_bytes(), true) {
            break;
        }
        lock += 1;
    }
    if lock == paths.len() {
        return Route::Direct;
    }
    #[cfg(verus_keep_ghost)]
    proof! {
        assert(has_pin(s@, paths@));
        reveal_strlit("Meta/tools-release.json");
        reveal_strlit("tools/");
        vstd::string::is_ascii_spec_bytes("Meta/tools-release.json");
        vstd::string::is_ascii_spec_bytes("tools/");
        assert(!is_tool(s@, paths@[lock as int])) by {
            assert("Meta/tools-release.json".spec_bytes().len() > 0);
            assert("tools/".spec_bytes().len() > 0);
            assert("Meta/tools-release.json".spec_bytes()[0] != "tools/".spec_bytes()[0]);
        }
    }
    if !base {
        return Route::MissingBase;
    }
    let mut retained = Vec::new();
    let mut pin = 0;
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant bounded(s@, paths@), i <= paths.len(), lock < paths.len(),
            !is_tool(s@, paths@[lock as int]),
            retained@ == keep(s@, paths@, i as nat),
            lock < i ==> pin < retained.len() && retained@[pin as int] == lock,
        decreases paths.len() - i,
    ))]
    while i < paths.len() {
        #[cfg(verus_keep_ghost)]
        proof! { reveal_with_fuel(keep, 2); }
        if i == lock {
            pin = retained.len();
        }
        if !matches_path_units(s, paths[i], "tools/".as_bytes(), false) {
            retained.push(i);
        }
        i += 1;
    }
    Route::Expand { retained, pin }
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    sorted(s@, result.0@), keys(s@, result.0@) == keys(s@, manifest(s@)),
    routes(s@, result.0@, base, result.1),
))]
pub(crate) fn affected(s: &[u16], base: bool) -> (Vec<Span>, Route) {
    let paths = select(s);
    let route = decide(s, paths.as_slice(), base);
    (paths, route)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_the_exact_pin_requires_a_base() {
        for path in [
            "",
            "tools/a",
            "Meta/tools-release.jsonx",
            "meta/tools-release.json",
            "Meta/tools-release.JSON",
            "Meta/tools-release.jso",
            "./Meta/tools-release.json",
            "Meta\\tools-release.json",
            "Meta/tools-release.json/",
            "Meta/tools-release.json\u{200b}",
        ] {
            let units: Vec<_> = path.encode_utf16().collect();
            for base in [false, true] {
                assert!(matches!(affected(&units, base).1, Route::Direct), "{path}");
            }
        }
        let units: Vec<_> = "../bad\0 tools/ \0\tMeta/tools-release.json\u{a0}"
            .encode_utf16()
            .collect();
        assert!(matches!(affected(&units, false).1, Route::MissingBase));
    }

    #[test]
    fn expansion_preserves_every_explicit_path_and_keeps_the_pin_for_validation() {
        let text =
            "tools/x\0tools\0tools/\0Tools/a\0tools/../b\0tools-x\0A\0Meta/tools-release.json\0\
                    tools\\x\0./tools/a\0A\0 Meta/tools-release.json \0\u{e000}";
        let units: Vec<_> = text.encode_utf16().collect();
        let (paths, Route::Expand { retained, pin }) = affected(&units, true) else {
            panic!("expected expansion");
        };
        let names: Vec<_> = paths
            .iter()
            .map(|p| String::from_utf16(&units[p.start..p.end]).unwrap())
            .collect();
        assert_eq!(
            names,
            [
                "./tools/a",
                "A",
                "Meta/tools-release.json",
                "Tools/a",
                "tools",
                "tools-x",
                "tools/",
                "tools/../b",
                "tools/x",
                "tools\\x",
                "\u{e000}"
            ]
        );
        assert_eq!(retained, [0, 1, 2, 3, 4, 5, 9, 10]);
        assert_eq!(pin, 2);
        assert_eq!(names[retained[pin]], "Meta/tools-release.json");
    }

    #[test]
    fn pin_offset_is_relative_to_the_retained_prefix() {
        let units: Vec<_> = "tools/a\0Meta/tools-release.json\0x"
            .encode_utf16()
            .collect();
        let input = [
            Span { start: 0, end: 7 },
            Span { start: 8, end: 31 },
            Span { start: 32, end: 33 },
        ];
        let Route::Expand { retained, pin } = decide(&units, &input, true) else {
            panic!("expected expansion");
        };
        assert_eq!(retained, [1, 2]);
        assert_eq!(pin, 0);
    }
}
