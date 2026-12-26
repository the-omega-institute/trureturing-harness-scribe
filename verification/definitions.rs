//! Scribe paths are normalized by the caller. Keep all stem bytes verbatim.
//! The two constructors reject inputs longer than u32::MAX. At most 15 bytes
//! are added to a valid path, so the output always fits a 64-bit Vec.
#[cfg(verus_keep_ghost)]
use crate::affected::at;
use crate::affected::path_matches;
#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) open spec fn scribe(p: Seq<u8>) -> bool {
        at(p, "Blueprint/".spec_bytes(), false) && at(p, ".scribe.cs".spec_bytes(), true)
    }

    pub(crate) open spec fn lean(p: Seq<u8>) -> bool {
        at(p, "D5/".spec_bytes(), false) && at(p, ".lean".spec_bytes(), true)
    }

    pub(crate) open spec fn projection(p: Seq<u8>) -> bool {
        at(p, "Golden/Projection/".spec_bytes(), false) && at(p, ".json".spec_bytes(), true)
    }

    pub(crate) open spec fn md(p: Seq<u8>) -> bool {
        at(p, "Blueprint/".spec_bytes(), false) && at(p, ".md".spec_bytes(), true)
    }

    pub(crate) open spec fn classified(p: Seq<u8>, code: u8) -> bool {
        &&& code <= 4
        &&& (code == 1 <==> scribe(p))
        &&& (code == 2 <==> lean(p))
        &&& (code == 3 <==> projection(p))
        &&& (code == 4 <==> md(p))
        &&& (code == 0 <==> !scribe(p) && !lean(p) && !projection(p) && !md(p))
    }

    // The four suffixes have distinct penultimate bytes.
    proof fn marker(p: Seq<u8>, suffix: &str)
        requires vstd::string::is_ascii(suffix), suffix@.len() >= 2,
        ensures at(p, suffix.spec_bytes(), true) ==>
            p[p.len() - 2] == suffix@[suffix@.len() - 2] as u8,
    {
        vstd::string::is_ascii_spec_bytes(suffix);
        let i = suffix@.len() - 2;
        assert(suffix.spec_bytes()[i] == suffix@[i] as u8);
    }
}

// A literal projection or change path must address the same key in a
// filesystem checkout and a snapshot. Known roles have fixed roots and
// nonempty suffixes, so only the segments between separators can alias.
#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) open spec fn distinct_at(p: Seq<u8>, i: int) -> bool {
        &&& p[i] != 0
        &&& p[i] == 47 ==> {
            &&& i == 0 || p[i - 1] != 47
            &&& i < 2 || p[i - 2] != 47 || p[i - 1] != 46
            &&& i < 3 || p[i - 3] != 47 || p[i - 2] != 46 || p[i - 1] != 46
        }
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (forall|i: int| 0 <= i < path.len() ==> #[trigger] distinct_at(path@, i)),
))]
pub(crate) fn unaliased(path: &[u8]) -> bool {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant
            i <= path.len(),
            forall|j: int| 0 <= j < i ==> #[trigger] distinct_at(path@, j),
        decreases path.len() - i,
    ))]
    while i < path.len() {
        if path[i] == 0
            || (path[i] == 47
                && ((i >= 1 && path[i - 1] == 47)
                    || (i >= 2 && path[i - 2] == 47 && path[i - 1] == 46)
                    || (i >= 3
                        && path[i - 3] == 47
                        && path[i - 2] == 46
                        && path[i - 1] == 46)))
        {
            #[cfg(verus_keep_ghost)]
            proof! { assert(!distinct_at(path@, i as int)); }
            return false;
        }
        #[cfg(verus_keep_ghost)]
        proof! { assert(distinct_at(path@, i as int)); }
        i += 1;
    }
    true
}

/// 1 = definition, 2 = Lean, 3 = projection, 4 = Markdown, 0 = unrelated.
#[cfg_attr(verus_keep_ghost, verus_spec(code => ensures classified(path@, code)))]
pub(crate) fn role(path: &[u8]) -> u8 {
    #[cfg(verus_keep_ghost)]
    proof! {
        reveal_strlit(".scribe.cs");
        reveal_strlit(".lean");
        reveal_strlit(".json");
        reveal_strlit(".md");
        marker(path@, ".scribe.cs");
        marker(path@, ".lean");
        marker(path@, ".json");
        marker(path@, ".md");
    }
    let blueprint = path_matches(path, "Blueprint/".as_bytes(), false);
    if blueprint && path_matches(path, ".scribe.cs".as_bytes(), true) {
        1
    } else if path_matches(path, "D5/".as_bytes(), false)
        && path_matches(path, ".lean".as_bytes(), true)
    {
        2
    } else if path_matches(path, "Golden/Projection/".as_bytes(), false)
        && path_matches(path, ".json".as_bytes(), true)
    {
        3
    } else if blueprint && path_matches(path, ".md".as_bytes(), true) {
        4
    } else {
        0
    }
}

#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) open spec fn defined(p: Seq<u8>, paired: bool, result: Option<Vec<u8>>) -> bool {
        &&& (result.is_some() <==> p.len() <= u32::MAX && (
            (scribe(p) && p.len() <= isize::MAX)
            || (lean(p) && p.len() + 15 <= isize::MAX)
            || (md(p) && paired && p.len() + 7 <= isize::MAX)))
        &&& match result {
            None => true,
            Some(out) => {
                &&& scribe(p) ==> out@ == p
                &&& lean(p) ==> out.len() == p.len() + 15
                    && out@ == "Blueprint/".spec_bytes()
                        + p.take(p.len() - 5) + ".scribe.cs".spec_bytes()
                &&& md(p) ==> out.len() == p.len() + 7
                    && out@ == p.take(p.len() - 3) + ".scribe.cs".spec_bytes()
            },
        }
    }

    pub(crate) open spec fn markdown_path(p: Seq<u8>, result: Option<Vec<u8>>) -> bool {
        &&& (result.is_some() <==> p.len() <= u32::MAX && (
            (md(p) && p.len() <= isize::MAX) || (scribe(p) && p.len() - 7 <= isize::MAX)))
        &&& match result {
            None => true,
            Some(out) => {
                &&& md(p) ==> out@ == p
                &&& scribe(p) ==> out.len() + 7 == p.len()
                    && out@ == p.take(p.len() - 10) + ".md".spec_bytes()
            },
        }
    }
}

// A Vec<u8> must fit in isize::MAX bytes, including on narrow targets.
#[cfg_attr(verus_keep_ghost, verus_spec(result =>
    requires prefix.len() + suffix.len() <= isize::MAX,
    ensures
        result.is_some() == (prefix.len() + stem.len() + suffix.len() <= isize::MAX),
        match result {
            Some(out) => out@ == prefix@ + stem@ + suffix@,
            None => true,
        },
))]
fn assemble(prefix: &[u8], stem: &[u8], suffix: &[u8]) -> Option<Vec<u8>> {
    let extra = prefix.len() + suffix.len();
    if stem.len() > isize::MAX as usize - extra {
        return None;
    }
    let total = stem.len() + extra;
    #[cfg(verus_keep_ghost)]
    proof! { assert(prefix.len() <= total <= isize::MAX); }
    let mut out = Vec::with_capacity(total);
    out.extend_from_slice(prefix);
    #[cfg(verus_keep_ghost)]
    proof! {
        assert(out@ =~= prefix@);
        assert(out.len() + stem.len() <= total);
    }
    out.extend_from_slice(stem);
    #[cfg(verus_keep_ghost)]
    proof! {
        assert(out@ =~= prefix@ + stem@);
        assert(out.len() + suffix.len() == total);
    }
    out.extend_from_slice(suffix);
    #[cfg(verus_keep_ghost)]
    proof! { assert(out@ =~= prefix@ + stem@ + suffix@); }
    Some(out)
}

/// Only paired planning derives a definition from a Markdown change.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    defined(path@, paired, result),
    usize::BITS == 64 ==> (result.is_some() <==> path.len() <= u32::MAX
        && (scribe(path@) || lean(path@) || (paired && md(path@)))),
))]
pub(crate) fn definition(path: &[u8], paired: bool) -> Option<Vec<u8>> {
    if path.len() > u32::MAX as usize {
        return None;
    }
    #[cfg(verus_keep_ghost)]
    proof! {
        reveal_strlit("Blueprint/");
        reveal_strlit(".scribe.cs");
        reveal_strlit(".lean");
        reveal_strlit(".md");
        vstd::string::is_ascii_spec_bytes("Blueprint/");
        vstd::string::is_ascii_spec_bytes(".scribe.cs");
        vstd::string::is_ascii_spec_bytes(".lean");
        vstd::string::is_ascii_spec_bytes(".md");
    }
    let suffix = ".scribe.cs".as_bytes();
    match role(path) {
        1 => assemble(&[], path, &[]),
        2 => assemble(
            "Blueprint/".as_bytes(),
            path.split_at(path.len() - 5).0,
            suffix,
        ),
        4 if paired => assemble(&[], path.split_at(path.len() - 3).0, suffix),
        _ => None,
    }
}

/// The Markdown counterpart of either Blueprint file.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    markdown_path(path@, result),
    usize::BITS == 64 ==> (result.is_some() <==> path.len() <= u32::MAX
        && (scribe(path@) || md(path@))),
))]
pub(crate) fn markdown(path: &[u8]) -> Option<Vec<u8>> {
    if path.len() > u32::MAX as usize {
        return None;
    }
    #[cfg(verus_keep_ghost)]
    proof! {
        reveal_strlit(".scribe.cs");
        reveal_strlit(".md");
        vstd::string::is_ascii_spec_bytes(".scribe.cs");
        vstd::string::is_ascii_spec_bytes(".md");
    }
    match role(path) {
        1 => assemble(&[], path.split_at(path.len() - 10).0, ".md".as_bytes()),
        4 => assemble(&[], path, &[]),
        _ => None,
    }
}

/// Select an existing definition (1), flag an orphan Markdown file (2), or skip (0).
#[cfg_attr(verus_keep_ghost, verus_spec(code => ensures
    code <= 2,
    (code == 1 <==> exists),
    (code == 2 <==> !exists && paired && markdown_exists),
    (code == 0 <==> !exists && (!paired || !markdown_exists)),
))]
pub(crate) fn select(exists: bool, markdown_exists: bool, paired: bool) -> u8 {
    if exists {
        1
    } else if paired && markdown_exists {
        2
    } else {
        0
    }
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::*;

    #[test]
    fn lean_keeps_the_root_and_strips_only_the_last_suffix() {
        let path = b"D5/part/\xff.lean.lean";
        assert_eq!(role(path), 2);
        assert_eq!(markdown(path), None);
        for paired in [false, true] {
            assert_eq!(
                definition(path, paired).unwrap(),
                b"Blueprint/D5/part/\xff.lean.scribe.cs"
            );
        }
        assert_eq!(
            definition(b"D5/.lean", false).unwrap(),
            b"Blueprint/D5/.scribe.cs"
        );
    }

    #[test]
    fn blueprint_pairing_preserves_the_whole_stem() {
        let pairs: &[(&[u8], &[u8])] = &[
            (b"Blueprint/.scribe.cs", b"Blueprint/.md"),
            (
                "Blueprint/D5/α.md.scribe.cs".as_bytes(),
                "Blueprint/D5/α.md.md".as_bytes(),
            ),
        ];
        for &(source, md) in pairs {
            assert_eq!(role(source), 1);
            assert_eq!(role(md), 4);
            assert_eq!(definition(source, false).as_deref(), Some(source));
            assert_eq!(definition(source, true).as_deref(), Some(source));
            assert_eq!(definition(md, false), None);
            assert_eq!(definition(md, true).as_deref(), Some(source));
            assert_eq!(markdown(source).as_deref(), Some(md));
            assert_eq!(markdown(md).as_deref(), Some(md));
        }
    }

    #[test]
    fn projections_and_unrelated_paths_have_no_direct_counterpart() {
        for (path, code) in [
            ("Golden/Projection/part/foo.lean.json", 3),
            ("", 0),
            ("Blueprint/.scribe.CS", 0),
            ("BlueprintX/a.scribe.cs", 0),
            ("blueprint/a.md", 0),
            ("Blueprint/a.md.bak", 0),
            ("./D5/a.lean", 0),
            ("D5/a.Lean", 0),
            ("D5/a.lean.json", 0),
            ("Golden/Projections/a.json", 0),
            ("Golden/Projection/a.JSON", 0),
        ] {
            let bytes = path.as_bytes();
            assert_eq!(role(bytes), code, "{path}");
            assert_eq!(definition(bytes, false), None, "{path}");
            assert_eq!(definition(bytes, true), None, "{path}");
            assert_eq!(markdown(bytes), None, "{path}");
        }
    }

    #[test]
    fn selection_covers_all_file_facts_in_both_modes() {
        for (exists, has_md, direct, paired) in [
            (false, false, 0, 0),
            (false, true, 0, 2),
            (true, false, 1, 1),
            (true, true, 1, 1),
        ] {
            assert_eq!(select(exists, has_md, false), direct);
            assert_eq!(select(exists, has_md, true), paired);
        }
    }
}
