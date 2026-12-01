#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[path = "../../../verification/bytes.rs"]
mod bytes;

pub struct Binding<'a> {
    pub name: &'a [u8],
    pub kind: &'a [u8],
    pub official_type: Option<&'a [u8]>,
}

#[cfg(verus_keep_ghost)]
verus! {
    pub open spec fn agrees(stored: Binding, actual: Binding) -> bool {
        stored.name@ == actual.name@ && stored.kind@ == actual.kind@ &&
        match stored.official_type {
            None => true,
            Some(address) => match actual.official_type {
                None => false,
                Some(measured) => address@ == measured@,
            }
        }
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures ok == agrees(*stored, *actual)))]
fn matches(stored: &Binding, actual: &Binding) -> bool {
    bytes::same(stored.name, actual.name)
        && bytes::same(stored.kind, actual.kind)
        && match (stored.official_type, actual.official_type) {
            (None, _) => true,
            (Some(expected), Some(observed)) => bytes::same(expected, observed),
            (Some(_), None) => false,
        }
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (stored_statement@ == compiled_statement@ && stored.len() == compiled.len() &&
        forall |i: int| 0 <= i < stored.len() ==> agrees(#[trigger] stored@[i], compiled@[i])),
))]
pub fn compare(
    stored_statement: &[u8],
    compiled_statement: &[u8],
    stored: &[Binding],
    compiled: &[Binding],
) -> bool {
    if !bytes::same(stored_statement, compiled_statement) || stored.len() != compiled.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= stored.len(), stored.len() == compiled.len(),
            forall |j: int| 0 <= j < i ==> agrees(#[trigger] stored@[j], compiled@[j]),
        decreases stored.len() - i,
    ))]
    while i < stored.len() {
        if !matches(&stored[i], &compiled[i]) {
            return false;
        }
        i += 1;
    }
    true
}
