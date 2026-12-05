#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[cfg_attr(verus_keep_ghost, verus_spec(required => ensures
    required == (compiled_theorem && in_statement && !private_name
        && current_public_source && !baseline_public_source && !validated_refutation)
))]
pub fn requires_registration(
    compiled_theorem: bool,
    in_statement: bool,
    private_name: bool,
    current_public_source: bool,
    baseline_public_source: bool,
    validated_refutation: bool,
) -> bool {
    compiled_theorem
        && in_statement
        && !private_name
        && current_public_source
        && !baseline_public_source
        && !validated_refutation
}
