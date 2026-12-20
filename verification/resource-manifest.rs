#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

pub(crate) struct Entry {
    pub(crate) file: u64,
    pub(crate) digest_high: u128,
    pub(crate) digest_low: u128,
}

// Each path receives the same rank in both arrays. Sorting retains all duplicate rows.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (requested.len() == present.len()
        && (forall|i: int| 0 <= i < requested.len() ==>
            (#[trigger] requested@[i]) == present@[i])
        && (forall|i: int, j: int| 0 <= i < j < requested.len() ==>
            (#[trigger] requested@[i]).file < (#[trigger] requested@[j]).file)),
))]
pub(crate) fn complete(requested: &[Entry], present: &[Entry]) -> bool {
    if requested.len() != present.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant
            i <= requested.len(), requested.len() == present.len(),
            forall|j: int| 0 <= j < i ==>
                (#[trigger] requested@[j]) == present@[j],
            forall|j: int, k: int| 0 <= j < k < i ==>
                (#[trigger] requested@[j]).file < (#[trigger] requested@[k]).file,
        decreases requested.len() - i,
    ))]
    while i < requested.len() {
        if requested[i].file != present[i].file
            || requested[i].digest_high != present[i].digest_high
            || requested[i].digest_low != present[i].digest_low
            || (i > 0 && requested[i - 1].file >= requested[i].file)
        {
            return false;
        }
        i += 1;
    }
    true
}
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn verify_input() -> Result<bool, String> {
    use std::collections::BTreeMap;
    use std::io::{self, BufRead};

    // The producer sends uppercase hex UTF-8 file names and lowercase SHA-256.
    // Intern both lists together, retaining duplicate entries and independent observations.
    let mut names = BTreeMap::<String, u64>::new();
    let mut requested = Vec::new();
    let mut present = Vec::new();
    for line in io::stdin().lock().lines() {
        let line = line.map_err(|e| e.to_string())?;
        let parts: Vec<_> = line.split('\t').collect();
        let [kind, path, digest] = parts.as_slice() else {
            return Err("invalid record".into());
        };
        if path.len() % 2 != 0
            || !path
                .bytes()
                .all(|b| b.is_ascii_digit() || (b'A'..=b'F').contains(&b))
            || digest.len() != 64
            || !digest
                .bytes()
                .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
        {
            return Err("invalid path encoding or SHA-256".into());
        }
        let next = u64::try_from(names.len()).map_err(|e| e.to_string())?;
        let file = *names.entry(path.to_string()).or_insert(next);
        let entry = Entry {
            file,
            digest_high: u128::from_str_radix(&digest[..32], 16).map_err(|e| e.to_string())?,
            digest_low: u128::from_str_radix(&digest[32..], 16).map_err(|e| e.to_string())?,
        };
        match *kind {
            "required" => requested.push(entry),
            "present" => present.push(entry),
            _ => return Err("invalid record kind".into()),
        }
    }
    requested.sort_unstable_by_key(|entry| entry.file);
    present.sort_unstable_by_key(|entry| entry.file);
    Ok(complete(&requested, &present))
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
fn main() {
    match verify_input() {
        Ok(true) => (),
        Ok(false) => std::process::exit(1),
        Err(message) => {
            eprintln!("{message}");
            std::process::exit(2);
        }
    }
}
