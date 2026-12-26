//! Case-sensitive repository paths. Module names preserve the original stem bytes
//! except for the change from path separators to module separators.
#[cfg(verus_keep_ghost)]
use crate::affected::{at, program, report};
use crate::affected::{path_matches, source_kind, Kind};
use crate::bytes::same;
#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) open spec fn frozen(p: Seq<u8>) -> bool {
        at(p, "Golden/Frozen/state/".spec_bytes(), false)
    }

    pub(crate) open spec fn classified(p: Seq<u8>, code: u8) -> bool {
        let lean = at(p, ".lean".spec_bytes(), true);
        &&& code <= 6
        &&& (code == 0 <==> !report(p) && !program(p) && !frozen(p))
        &&& (code == 1 <==> p == "Trureturing.lean".spec_bytes()
            || (lean && at(p, "Reg/".spec_bytes(), false)))
        &&& (code == 2 <==> lean && at(p, "D5/".spec_bytes(), false))
        &&& (code == 3 <==> program(p) && at(p, "src/".spec_bytes(), false))
        &&& (code == 4 <==> program(p) && at(p, "tools/lean-inspector/".spec_bytes(), false))
        &&& (code == 5 <==> program(p) && at(p, "tools/lean-inspector-interface/".spec_bytes(), false))
        &&& (code == 6 <==> frozen(p))
    }

    proof fn prefix_byte(p: Seq<u8>, root: &str, i: int)
        requires vstd::string::is_ascii(root), 0 <= i < root@.len(),
        ensures at(p, root.spec_bytes(), false) ==> p[i] == root@[i] as u8,
    {
        vstd::string::is_ascii_spec_bytes(root);
        assert(root.spec_bytes()[i] == root@[i] as u8);
    }

    // The two inspector roots first differ immediately after "lean-inspector".
    proof fn distinct_roots(p: Seq<u8>)
        ensures
            report(p) ==> !program(p) && !frozen(p),
            program(p) ==> !frozen(p),
            at(p, "D5/".spec_bytes(), false) ==>
                p != "Trureturing.lean".spec_bytes() && !at(p, "Reg/".spec_bytes(), false),
            at(p, "src/".spec_bytes(), false) ==>
                !at(p, "tools/lean-inspector/".spec_bytes(), false)
                && !at(p, "tools/lean-inspector-interface/".spec_bytes(), false),
            at(p, "tools/lean-inspector/".spec_bytes(), false) ==>
                !at(p, "tools/lean-inspector-interface/".spec_bytes(), false),
    {
        reveal_strlit("Trureturing.lean");
        vstd::string::is_ascii_spec_bytes("Trureturing.lean");
        assert("Trureturing.lean".spec_bytes()[0] == 'T' as u8);
        reveal_strlit("Reg/");
        reveal_strlit("D5/");
        reveal_strlit("src/");
        reveal_strlit("tools/lean-inspector/");
        reveal_strlit("tools/lean-inspector-interface/");
        reveal_strlit("Golden/Frozen/state/");
        prefix_byte(p, "Reg/", 0);
        prefix_byte(p, "D5/", 0);
        prefix_byte(p, "src/", 0);
        prefix_byte(p, "tools/lean-inspector/", 0);
        prefix_byte(p, "tools/lean-inspector-interface/", 0);
        prefix_byte(p, "Golden/Frozen/state/", 0);
        prefix_byte(p, "tools/lean-inspector/", 20);
        prefix_byte(p, "tools/lean-inspector-interface/", 20);
    }
}

/// Codes 1 and 2 are reports (only 2 can have a Reg mirror). Codes 3 through 5
/// are programs in src, inspector and interface order. Frozen state is 6, all other paths are 0.
#[cfg_attr(verus_keep_ghost, verus_spec(code => ensures classified(path@, code)))]
pub(crate) fn classify(path: &[u8]) -> u8 {
    #[cfg(verus_keep_ghost)]
    proof! { distinct_roots(path@); }
    match source_kind(path) {
        Kind::Report if path_matches(path, "D5/".as_bytes(), false) => 2,
        Kind::Report => 1,
        Kind::Program if path_matches(path, "src/".as_bytes(), false) => 3,
        Kind::Program if path_matches(path, "tools/lean-inspector/".as_bytes(), false) => 4,
        Kind::Program => 5,
        Kind::Absent if path_matches(path, "Golden/Frozen/state/".as_bytes(), false) => 6,
        Kind::Absent => 0,
    }
}

#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) open spec fn stem_start(p: Seq<u8>) -> nat {
        if report(p) { 0 }
        else if at(p, "src/".spec_bytes(), false) { "src/".spec_bytes().len() }
        else if at(p, "tools/lean-inspector/".spec_bytes(), false) {
            "tools/lean-inspector/".spec_bytes().len()
        } else { "tools/lean-inspector-interface/".spec_bytes().len() }
    }

    pub(crate) open spec fn dotted(b: u8) -> u8 {
        if b == '/' as u8 { '.' as u8 } else { b }
    }

    pub(crate) open spec fn named(p: Seq<u8>, result: Option<Vec<u8>>) -> bool {
        match result {
            None => !report(p) && !program(p),
            Some(name) => {
                &&& report(p) || program(p)
                &&& stem_start(p) + name.len() + 5 == p.len()
                &&& forall|i: int| 0 <= i < name.len() ==>
                    #[trigger] name@[i] == dotted(p[stem_start(p) + i])
            }
        }
    }

    // A root ends in '/', which cannot overlap any byte of the suffix.
    proof fn root_fits(p: Seq<u8>, root: &str)
        requires
            vstd::string::is_ascii(root), root@.len() > 0, root@[root@.len() - 1] == '/',
            at(p, root.spec_bytes(), false), at(p, ".lean".spec_bytes(), true),
        ensures root.spec_bytes().len() + 5 <= p.len(),
    {
        reveal_strlit(".lean");
        vstd::string::is_ascii_spec_bytes(".lean");
        vstd::string::is_ascii_spec_bytes(root);
        let last = root@.len() - 1;
        prefix_byte(p, root, last);
        if root.spec_bytes().len() + 5 > p.len() {
            let i = last - (p.len() - 5);
            assert(0 <= i < 5);
            assert(".lean".spec_bytes()[i] != '/' as u8) by {
                assert(i == 0 || i == 1 || i == 2 || i == 3 || i == 4);
            }
            assert(p[last] == ".lean".spec_bytes()[i]);
        }
    }

    proof fn stem_fits(p: Seq<u8>)
        requires report(p) || program(p),
        ensures stem_start(p) + 5 <= p.len(),
    {
        if report(p) {
            reveal_strlit("Trureturing.lean");
            reveal_strlit(".lean");
            vstd::string::is_ascii_spec_bytes("Trureturing.lean");
            vstd::string::is_ascii_spec_bytes(".lean");
        } else if at(p, "src/".spec_bytes(), false) {
            reveal_strlit("src/");
            root_fits(p, "src/");
        } else if at(p, "tools/lean-inspector/".spec_bytes(), false) {
            reveal_strlit("tools/lean-inspector/");
            root_fits(p, "tools/lean-inspector/");
        } else {
            reveal_strlit("tools/lean-inspector-interface/");
            root_fits(p, "tools/lean-inspector-interface/");
        }
    }
}

/// Strip one program root and the final extension. A module may have an empty name.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures named(path@, result)))]
pub(crate) fn module(path: &[u8]) -> Option<Vec<u8>> {
    let start = match classify(path) {
        1 | 2 => 0,
        3 => "src/".as_bytes().len(),
        4 => "tools/lean-inspector/".as_bytes().len(),
        5 => "tools/lean-inspector-interface/".as_bytes().len(),
        _ => return None,
    };
    #[cfg(verus_keep_ghost)]
    proof! {
        stem_fits(path@);
        assert(start == stem_start(path@));
    }
    let end = path.len() - 5;
    let mut name = Vec::with_capacity(end - start);
    let mut i = start;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant
            start <= i <= end, end + 5 == path.len(),
            name.len() == i - start,
            forall|j: int| 0 <= j < name.len() ==>
                #[trigger] name@[j] == dotted(path@[start + j]),
        decreases end - i,
    ))]
    while i < end {
        let byte = path[i];
        name.push(if byte == '/' as u8 { '.' as u8 } else { byte });
        i += 1;
    }
    Some(name)
}

/// `changed` is membership in the full change set, before filtering import seeds.
#[cfg_attr(verus_keep_ghost, verus_spec(read => ensures
    read == (path@ == "lean-report-inputs.json".spec_bytes() ||
        if check {
            report(path@) || program(path@) || frozen(path@)
        } else {
            (imports && (report(path@) || program(path@)))
            || (archive && path@ == ".config/mise/conf.d/compiled-judge-runtime.toml".spec_bytes())
            || (changed && frozen(path@))
            || at(path@, "Meta/".spec_bytes(), false)
            || at(path@, "Golden/Projection/".spec_bytes(), false)
        }),
))]
pub(crate) fn body(path: &[u8], check: bool, imports: bool, archive: bool, changed: bool) -> bool {
    let profile = ".config/mise/conf.d/compiled-judge-runtime.toml".as_bytes();
    let code = classify(path);
    let source = 1 <= code && code <= 5;
    same(path, "lean-report-inputs.json".as_bytes())
        || if check {
            source || code == 6
        } else {
            (imports && source)
                || (archive && same(path, profile))
                || (changed && code == 6)
                || path_matches(path, "Meta/".as_bytes(), false)
                || path_matches(path, "Golden/Projection/".as_bytes(), false)
        }
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::*;

    #[test]
    fn class_and_name() {
        let cases: &[(&[u8], u8, &[u8])] = &[
            (b"Trureturing.lean", 1, b"Trureturing"),
            (b"Reg/D5/lakefile.lean", 1, b"Reg.D5.lakefile"),
            (b"D5/lakefile.lean", 2, b"D5.lakefile"),
            (b"D5/.lean", 2, b"D5."),
            (b"src/.lean", 3, b""),
            (b"src/src/A.lean.lean", 3, b"src.A.lean"),
            (b"src/\xff/\0\\B.lean", 3, b"\xff.\0\\B"),
            (
                "tools/lean-inspector/α//A.B.lean".as_bytes(),
                4,
                "α..A.B".as_bytes(),
            ),
            (
                b"tools/lean-inspector-interface/Lakefile.lean",
                5,
                b"Lakefile",
            ),
        ];
        for &(path, code, name) in cases {
            assert_eq!(classify(path), code, "{path:?}");
            assert_eq!(module(path).as_deref(), Some(name), "{path:?}");
        }
        for path in [
            "",
            "Trureturing.leanx",
            "xTrureturing.lean",
            "d5/A.lean",
            "D5/A.LEAN",
            "Reg/A.lean.json",
            "src/lakefile.lean",
            "src/A/lakefile.lean",
            "tools/lean-inspector/lakefile.lean",
            "tools/lean-inspector-interface/X/lakefile.lean",
            "tools/lean-inspectorX/A.lean",
            "Golden/Frozen/state",
            "Golden/Frozen/states/A",
        ] {
            assert_eq!(classify(path.as_bytes()), 0, "{path}");
            assert_eq!(module(path.as_bytes()), None, "{path}");
        }
        for path in [
            "Golden/Frozen/state/",
            "Golden/Frozen/state/A.lean",
            "Golden/Frozen/state/x",
        ] {
            assert_eq!(classify(path.as_bytes()), 6, "{path}");
            assert_eq!(module(path.as_bytes()), None, "{path}");
        }
    }

    #[test]
    fn snapshot_bodies() {
        for bits in 0..16 {
            let (check, imports, archive, changed) =
                (bits & 1 != 0, bits & 2 != 0, bits & 4 != 0, bits & 8 != 0);
            for (path, expected) in [
                ("Reg/A.lean", check || imports),
                ("D5/A.lean", check || imports),
                ("src/.lean", check || imports),
                ("tools/lean-inspector/X.lean", check || imports),
                ("tools/lean-inspector-interface/X.lean", check || imports),
                ("src/lakefile.lean", false),
                ("Golden/Frozen/state/x", check || changed),
                ("lean-report-inputs.json", true),
                ("lean-report-inputs.json.bak", false),
                (
                    ".config/mise/conf.d/compiled-judge-runtime.toml",
                    !check && archive,
                ),
                (".config/mise/conf.d/compiled-judge-runtime.toml.bak", false),
                ("Meta/X", !check),
                ("Golden/Projection/a/b", !check),
                ("xMeta/", false),
                ("Golden/Projections/a", false),
            ] {
                assert_eq!(
                    body(path.as_bytes(), check, imports, archive, changed),
                    expected,
                    "{path} {bits:04b}"
                );
            }
        }
    }
}
