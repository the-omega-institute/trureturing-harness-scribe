#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[path = "../../../verification/bytes.rs"]
mod bytes;

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (library@ == "OmegaInit"@ || library@ == "OmegaMath"@),
))]
fn omega_library(library: &str) -> bool {
    #[cfg(verus_keep_ghost)]
    proof! {
        vstd::utf8::encode_utf8_decode_utf8(library@);
        vstd::utf8::encode_utf8_decode_utf8("OmegaInit"@);
        vstd::utf8::encode_utf8_decode_utf8("OmegaMath"@);
    }
    bytes::same(library.as_bytes(), "OmegaInit".as_bytes())
        || bytes::same(library.as_bytes(), "OmegaMath".as_bytes())
}

#[cfg_attr(verus_keep_ghost, verus_spec(marked => ensures
    marked == (measured_no_axioms && libraries.len() > 0 &&
       forall |i: int| 0 <= i < libraries.len() ==>
           (#[trigger] libraries@[i])@ == "OmegaInit"@ || libraries@[i]@ == "OmegaMath"@),
))]
pub fn omega_only_axiom_free(libraries: &[String], measured_no_axioms: bool) -> bool {
    if !measured_no_axioms || libraries.is_empty() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= libraries.len(),
            forall |j: int| 0 <= j < i ==>
                (#[trigger] libraries@[j])@ == "OmegaInit"@ || libraries@[j]@ == "OmegaMath"@,
        decreases libraries.len() - i,
    ))]
    while i < libraries.len() {
        if !omega_library(libraries[i].as_str()) {
            return false;
        }
        i += 1;
    }
    true
}
