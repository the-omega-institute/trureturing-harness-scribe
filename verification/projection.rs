//! Statement projection reconciliation for an explicit change set.
//! Each flag records membership of that path in the same run's registered inputs.
#[cfg(verus_keep_ghost)]
use crate::affected::at;
use crate::affected::path_matches;
#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) open spec fn triggers(change: (&[u8], bool)) -> bool {
        let path = change.0@;
        let fixture = at(path, "Golden/Projection/".spec_bytes(), false)
            && at(path, ".json".spec_bytes(), true);
        let definition = at(path, "Blueprint/".spec_bytes(), false)
            && at(path, ".scribe.cs".spec_bytes(), true);
        fixture || (change.1 && !definition)
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(hit => ensures hit == triggers(change)))]
fn matches_change(change: (&[u8], bool)) -> bool {
    let (path, registered) = change;
    if path_matches(path, "Golden/Projection/".as_bytes(), false)
        && path_matches(path, ".json".as_bytes(), true)
    {
        return true;
    }
    registered
        && !(path_matches(path, "Blueprint/".as_bytes(), false)
            && path_matches(path, ".scribe.cs".as_bytes(), true))
}

#[cfg_attr(verus_keep_ghost, verus_spec(needed => ensures
    needed == (exists|j: int| 0 <= j < changes.len() && triggers(#[trigger] changes@[j])),
))]
pub(crate) fn required(changes: &[(&[u8], bool)]) -> bool {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= changes.len(),
            forall|j: int| 0 <= j < i ==> !triggers(#[trigger] changes@[j]),
        decreases changes.len() - i,
    ))]
    while i < changes.len() {
        if matches_change(changes[i]) {
            return true;
        }
        i += 1;
    }
    false
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::required;

    #[test]
    fn fixtures_require_both_exact_boundaries_without_registration() {
        assert!(required(&[(b"Golden/Projection/.json", false)]));
        assert!(required(&[(b"Golden/Projection/A.txt", true)]));
        assert!(!required(&[
            (b"golden/Projection/A.json", false),
            (b"Golden/ProjectionX/A.json", false),
            (b"Golden/Projection/A.JSON", false),
            (b"Golden/Projection/A.json.bak", false),
        ]));
    }

    #[test]
    fn only_blueprint_definitions_are_excluded_from_registered_inputs() {
        assert!(!required(&[(b"Blueprint/A.scribe.cs", true)]));
        assert!(required(&[(b"blueprint/A.scribe.cs", true)]));
        assert!(required(&[(b"Blueprint/A.Scribe.cs", true)]));
        assert!(required(&[(b"Blueprint/A.cs", true)]));
        assert!(required(&[(b"BlueprintX/A.scribe.cs", true)]));
    }

    #[test]
    fn one_matching_entry_is_necessary_and_sufficient() {
        let definition = ("Blueprint/A.scribe.cs".as_bytes(), true);
        let source = "D5/A.lean".as_bytes();
        assert!(!required(&[]));
        assert!(!required(&[definition, (source, false)]));
        assert!(required(&[definition, (source, true)]));
        assert!(required(&[
            (source, false),
            ("Golden/Projection/nested/\u{03bb}.json".as_bytes(), false),
            definition,
        ]));
    }
}
