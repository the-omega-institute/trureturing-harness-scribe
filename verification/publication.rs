#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[cfg_attr(verus_keep_ghost, verus_spec(equal => ensures equal == (left@ == right@)))]
fn same(left: &[u8], right: &[u8]) -> bool {
    if left.len() != right.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= left.len(), left.len() == right.len(),
            forall|j: int| 0 <= j < i ==> #[trigger] left@[j] == right@[j],
        decreases left.len() - i,
    ))]
    while i < left.len() {
        if left[i] != right[i] {
            return false;
        }
        i += 1;
    }
    #[cfg(verus_keep_ghost)]
    proof! { assert(left@ =~= right@); }
    true
}

struct Coordinates<'a> {
    source: &'a [u8],
    producer: &'a [u8],
    record_sha: &'a [u8],
}

#[cfg_attr(verus_keep_ghost, verus_spec(accepted => ensures
    accepted == (protected_dev && repository && (!from_workflow || (upstream_success && same_repository))
        && verified.source@ == published.source@ && verified.producer@ == published.producer@
        && verified.record_sha@ == published.record_sha@),
))]
fn admit(
    protected_dev: bool,
    repository: bool,
    from_workflow: bool,
    upstream_success: bool,
    same_repository: bool,
    verified: &Coordinates,
    published: &Coordinates,
) -> bool {
    protected_dev
        && repository
        && (!from_workflow || (upstream_success && same_repository))
        && same(verified.source, published.source)
        && same(verified.producer, published.producer)
        && same(verified.record_sha, published.record_sha)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn run() -> Result<bool, String> {
    use std::env;
    let fields: Vec<String> = env::args().skip(1).collect();
    let [repository, git_ref, protected, event, upstream_repository, conclusion, expected_source, expected_producer, expected_hash, source, producer, observed_hash] =
        fields.as_slice()
    else {
        return Err("expected workflow context, independent source/producer/record hash and observed coordinates".into());
    };
    let oid = |s: &str| {
        matches!(s.len(), 40 | 64)
            && s.bytes()
                .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
    };
    if !oid(expected_source)
        || !oid(expected_producer)
        || expected_hash.len() != 64
        || !oid(expected_hash)
    {
        return Err("invalid expected publication identity".into());
    }
    let expected = Coordinates {
        source: expected_source.as_bytes(),
        producer: expected_producer.as_bytes(),
        record_sha: expected_hash.as_bytes(),
    };
    let observed = Coordinates {
        source: source.as_bytes(),
        producer: producer.as_bytes(),
        record_sha: observed_hash.as_bytes(),
    };
    Ok(admit(
        same(git_ref.as_bytes(), b"refs/heads/dev") && same(protected.as_bytes(), b"true"),
        same(repository.as_bytes(), b"the-omega-institute/trureturing"),
        same(event.as_bytes(), b"workflow_run"),
        same(conclusion.as_bytes(), b"success"),
        same(upstream_repository.as_bytes(), repository.as_bytes()),
        &expected,
        &observed,
    ))
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn main() {
    match run() {
        Ok(true) => println!("Truth publication eligible"),
        Ok(false) => {
            eprintln!("Truth publication ineligible");
            std::process::exit(1);
        }
        Err(error) => {
            eprintln!("{error}");
            std::process::exit(2);
        }
    }
}
