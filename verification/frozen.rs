//! Frozen-state decisions for an existing report owner.
use crate::bytes::same;
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

/// A missing baseline or old file gives no previous bytes. An absent or
/// unread current file gives no current bytes. A present file may be empty.
#[cfg_attr(verus_keep_ghost, verus_spec(needed => ensures
    needed == (previous.is_some() && current.is_some()
        && previous.unwrap()@ != current.unwrap()@),
))]
pub(crate) fn needs_records(previous: Option<&[u8]>, current: Option<&[u8]>) -> bool {
    match (previous, current) {
        (Some(old), Some(new)) => !same(old, new),
        _ => false,
    }
}

/// Compare decoded statement IDs and ordered (declaration name key, kind)
/// pairs as UTF-8 bytes. Repeated declarations retain their positions.
#[cfg_attr(verus_keep_ghost, verus_spec(only => ensures
    only == (before@ == after@ && left.len() == right.len()
        && forall|j: int| 0 <= j < left.len() ==>
            (#[trigger] left@[j]).0@ == right@[j].0@ && left@[j].1@ == right@[j].1@),
))]
pub(crate) fn owner_only(
    before: &[u8],
    after: &[u8],
    left: &[(&[u8], &[u8])],
    right: &[(&[u8], &[u8])],
) -> bool {
    if !same(before, after) || left.len() != right.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant
            before@ == after@,
            i <= left.len() == right.len(),
            forall|j: int| 0 <= j < i ==>
                (#[trigger] left@[j]).0@ == right@[j].0@ && left@[j].1@ == right@[j].1@,
        decreases left.len() - i,
    ))]
    while i < left.len() {
        let (left_name, left_kind) = left[i];
        let (right_name, right_kind) = right[i];
        if !same(left_name, right_name) || !same(left_kind, right_kind) {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::{needs_records, owner_only};

    const ID: &[u8] = b"sha256:0000000000000000000000000000000000000000000000000000000000000000";
    const A: (&[u8], &[u8]) = (b"A", b"theorem");
    const B: (&[u8], &[u8]) = (b"B", b"theorem");

    #[test]
    fn both_files_must_be_present() {
        assert!(!needs_records(None, None));
        assert!(!needs_records(None, Some(b"current")));
        assert!(!needs_records(Some(b"previous"), None));
        assert!(!needs_records(Some(b""), Some(b"")));
        assert!(needs_records(Some(b""), Some(b"current")));
        assert!(needs_records(Some(b"previous"), Some(b"")));
    }

    #[test]
    fn only_different_raw_bytes_require_decoding() {
        let raw = b"\xff\0x";
        let copy = raw.to_vec();
        assert!(!needs_records(Some(raw), Some(&copy)));
        assert!(needs_records(Some(raw), Some(b"\xff\0y")));
        assert!(needs_records(Some(raw), Some(b"\xff\0x\n")));
    }

    #[test]
    fn empty_inventories_still_require_identical_ids() {
        let mut other = ID.to_vec();
        assert!(owner_only(ID, &other, &[], &[]));
        *other.last_mut().unwrap() = b'1';
        assert!(!owner_only(ID, &other, &[], &[]));
        assert!(!owner_only(ID, &other, &[A], &[A]));
        assert!(!owner_only(ID, ID, &[], &[A]));
        assert!(!owner_only(ID, ID, &[A], &[]));
    }

    #[test]
    fn both_fields_must_match_at_every_position() {
        let name = "M.\u{03bb}".as_bytes();
        let entry = (name, A.1);
        let other_name = ("M.\u{03bc}".as_bytes(), A.1);
        let other_kind = (name, b"axiom".as_slice());
        assert!(owner_only(ID, ID, &[A, entry], &[A, entry]));
        assert!(!owner_only(ID, ID, &[A, entry], &[A, other_name]));
        assert!(!owner_only(ID, ID, &[A, entry], &[A, other_kind]));
    }

    #[test]
    fn order_and_repeated_entries_are_significant() {
        assert!(owner_only(ID, ID, &[B, A, A], &[B, A, A]));
        assert!(!owner_only(ID, ID, &[B, A, A], &[A, B, A]));
        assert!(!owner_only(ID, ID, &[B, A, A], &[B, B, A]));
        assert!(!owner_only(ID, ID, &[B, A, A], &[B, A]));
        assert!(!owner_only(ID, ID, &[B, A], &[B, A, A]));
    }
}
