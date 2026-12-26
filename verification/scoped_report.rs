//! Scoped Lean Report admission and per-module source binding.
#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[repr(i32)]
#[cfg_attr(test, derive(Debug, PartialEq, Eq))]
#[derive(Clone, Copy)]
pub enum Route {
    OmitReport = 1,
    RequireReport = 2,
    ReadReport = 3,
    SelectDefinitions = 4,
    SelectionFailure = 5,
    RequireTargets = 6,
    CheckEmpty = 7,
}

// Specify the ABI values consumed by the caller as well as the branch conditions.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result as i32 == 1) == (targets == 0 && report),
    (result as i32 == 2) == (targets > 0 && !report),
    (result as i32 == 3) == (targets > 0 && report),
    (result as i32 == 4) == (targets == 0 && !report && !ready),
    (result as i32 == 5) == (targets == 0 && !report && ready && failed),
    (result as i32 == 6) == (targets == 0 && !report && ready && !failed && paths > 0),
    (result as i32 == 7) == (targets == 0 && !report && ready && !failed && paths == 0),
))]
#[no_mangle]
pub extern "C" fn scoped_report_input_v1(
    targets: u32,
    report: bool,
    ready: bool,
    failed: bool,
    paths: u32,
) -> Route {
    if targets > 0 {
        if report {
            Route::ReadReport
        } else {
            Route::RequireReport
        }
    } else if report {
        Route::OmitReport
    } else if !ready {
        Route::SelectDefinitions
    } else if failed {
        Route::SelectionFailure
    } else if paths > 0 {
        Route::RequireTargets
    } else {
        Route::CheckEmpty
    }
}

mod bytes;

#[repr(i32)]
#[cfg_attr(test, derive(Debug, PartialEq, Eq))]
#[derive(Clone, Copy)]
pub enum Binding {
    UnknownModule = 1,
    UnexpectedPath = 2,
    ReadSource = 3,
    StaleSource = 4,
    Ordinary = 5,
    ReadSingleton = 6,
    ProtectedMismatch = 7,
    Protected = 8,
}

// Recheck the earlier observations at each stage. Late facts cannot suppress
// an earlier refusal, even if the caller provides every field in one call.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result as i32 == match expected {
        None => 1i32,
        Some(p) => if path@ != p@ { 2 } else {
            match source {
                None => 3,
                Some((claimed, actual)) => if claimed@ != actual@ { 4 } else {
                    match selected {
                        None => 5,
                        Some(d) => match singleton {
                            None => 6,
                            Some(s) => if d@ != s@ { 7 } else { 8 },
                        },
                    }
                },
            }
        },
    },
))]
fn bind(
    path: &[u8],
    expected: Option<&[u8]>,
    source: Option<(&[u8], &[u8])>,
    selected: Option<&[u8]>,
    singleton: Option<&[u8]>,
) -> Binding {
    let Some(p) = expected else {
        return Binding::UnknownModule;
    };
    if !bytes::same(path, p) {
        return Binding::UnexpectedPath;
    }
    let Some((claimed, actual)) = source else {
        return Binding::ReadSource;
    };
    if !bytes::same(claimed, actual) {
        return Binding::StaleSource;
    }
    let Some(digest) = selected else {
        return Binding::Ordinary;
    };
    let Some(measured) = singleton else {
        return Binding::ReadSingleton;
    };
    if bytes::same(digest, measured) {
        Binding::Protected
    } else {
        Binding::ProtectedMismatch
    }
}

// Only the borrowed CLR string representation crosses the unchecked boundary.
#[cfg(not(verus_keep_ghost))]
mod abi {
    use super::{bind, Binding};

    /// # Safety
    /// Each non-null pointer must refer to the specified number of UTF-16
    /// code units, pinned and immutable until return. All supported RIDs are
    /// 64-bit. A null pointer denotes absence, distinct from an empty string.
    #[no_mangle]
    pub unsafe extern "C" fn scoped_report_binding_v1(
        path: *const u16,
        path_len: u32,
        expected: *const u16,
        expected_len: u32,
        claimed: *const u16,
        claimed_len: u32,
        actual: *const u16,
        actual_len: u32,
        selected: *const u16,
        selected_len: u32,
        singleton: *const u16,
        singleton_len: u32,
    ) -> Binding {
        // SAFETY: the CLR owns each buffer for this synchronous call. Compare
        // all code units, including embedded zeros, without normalization.
        let field = |ptr: *const u16, len: u32| {
            (!ptr.is_null())
                .then(|| unsafe { std::slice::from_raw_parts(ptr.cast::<u8>(), len as usize * 2) })
        };
        bind(
            field(path, path_len).unwrap_or_default(),
            field(expected, expected_len),
            field(claimed, claimed_len).zip(field(actual, actual_len)),
            field(selected, selected_len),
            field(singleton, singleton_len),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::{scoped_report_input_v1 as decide, Route::*};

    #[test]
    fn target_manifest_and_report_presence_precede_selection() {
        for ready in [false, true] {
            assert_eq!(decide(0, true, ready, true, 1), OmitReport);
            for count in [1, 2, u32::MAX] {
                assert_eq!(decide(count, false, ready, true, 1), RequireReport);
                assert_eq!(decide(count, true, ready, true, 1), ReadReport);
            }
        }
    }

    #[test]
    fn only_a_successful_empty_selection_allows_empty_content_checks() {
        assert_eq!(decide(0, false, false, false, 0), SelectDefinitions);
        assert_eq!(decide(0, false, false, true, 1), SelectDefinitions);
        assert_eq!(decide(0, false, true, false, 0), CheckEmpty);
        assert_eq!(decide(0, false, true, false, 1), RequireTargets);
        assert_eq!(decide(0, false, true, true, 0), SelectionFailure);
        assert_eq!(decide(0, false, true, true, u32::MAX), SelectionFailure);
    }

    #[test]
    fn address_then_source_then_protected_digest() {
        use super::{bind, Binding::*};
        let stale: Option<(&[u8], &[u8])> = Some((b"sha256:aa", b"sha256:ab"));
        let row = |expected, source, selection, digest| {
            bind(b"path", expected, source, selection, digest)
        };
        let selected: Option<&[u8]> = Some(b"ab");
        let wrong: Option<&[u8]> = Some(b"aa");
        assert_eq!(row(None, None, None, None), UnknownModule);
        assert_eq!(row(Some(b"other"), None, None, None), UnexpectedPath);
        assert_eq!(row(None, stale, selected, wrong), UnknownModule);
        assert_eq!(row(Some(b""), stale, selected, wrong), UnexpectedPath);
        let known: Option<&[u8]> = Some(b"path");
        assert_eq!(row(known, None, selected, wrong), ReadSource);
        assert_eq!(row(known, stale, selected, wrong), StaleSource);
        assert_eq!(row(known, stale, None, None), StaleSource);
        let current: Option<(&[u8], &[u8])> = Some((b"sha256:ab", b"sha256:ab"));
        assert_eq!(row(known, current, None, wrong), Ordinary);
        assert_eq!(row(known, current, Some(b""), None), ReadSingleton);
        assert_eq!(row(known, current, selected, wrong), ProtectedMismatch);
        assert_eq!(row(known, current, selected, selected), Protected);
    }

    #[test]
    fn export_compares_every_utf16_unit_and_preserves_absence() {
        use super::{abi::scoped_report_binding_v1, Binding::*};
        let path: Vec<_> = "D5/a\0😀.lean".encode_utf16().collect();
        let mut other = path.clone();
        other[6] += 1;
        let len = path.len() as u32;
        let value = path.as_ptr();
        let null = std::ptr::null();
        // SAFETY: both backing vectors stay live and immutable throughout.
        unsafe {
            let call = |expected, selected, size| {
                scoped_report_binding_v1(
                    value, len, expected, len, value, len, value, len, selected, size, value, len,
                )
            };
            assert_eq!(call(other.as_ptr(), value, len), UnexpectedPath);
            assert_eq!(call(value, null, 0), Ordinary);
            assert_eq!(call(value, value, 0), ProtectedMismatch);
            assert_eq!(call(value, value, len) as i32, 8);
        }
    }
}
