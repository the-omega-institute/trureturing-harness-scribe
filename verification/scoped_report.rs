//! Admission before loading a scoped Lean Report. The CLR supplies parsed counts
//! and observes the selector only in response to SelectDefinitions.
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
}
