//! Decisions shared by the installed writer and the strict Verus build.
use crate::bytes::same;
#[cfg(verus_keep_ghost)]
use vstd::{prelude::*, string::StringSliceAdditionalSpecFns};

#[cfg_attr(test, derive(Debug, PartialEq))]
pub(crate) enum Action {
    Unstable,
    Current,
    Stale,
    Write,
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (regular && shared),
))]
pub(crate) fn accessible(regular: bool, shared: bool) -> bool {
    regular && shared
}

#[cfg_attr(test, derive(Debug, PartialEq))]
pub(crate) enum Commit {
    Refuse,
    Reread,
    Create,
    Replace,
}

// Check the live parent in both cases. An absent destination has no previous
// bytes or access policy to preserve, and still needs no-replace publication.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (bound && staged && (!replacing || (prior && access))),
))]
pub(crate) fn publication_intact(
    bound: bool,
    staged: bool,
    replacing: bool,
    prior: bool,
    access: bool,
) -> bool {
    bound && staged && (!replacing || (prior && access))
}

// A competing rename can drop the previous link count to zero. It can
// never authorize a reread after a failed integrity check.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == Commit::Create) == (intact && size == expected && stage_links == 1 && !existing),
    (result == Commit::Replace) == (intact && size == expected && stage_links == 1 &&
        existing && !superseded && links == 1),
    (result == Commit::Reread) == (intact && size == expected && stage_links == 1 &&
        existing && superseded && links <= 1),
    (result == Commit::Refuse) == (!intact || size != expected || stage_links != 1 ||
        (existing && (links > 1 || (!superseded && links == 0)))),
))]
pub(crate) fn commit(
    size: u64,
    expected: u64,
    stage_links: u64,
    existing: bool,
    intact: bool,
    links: u64,
    superseded: bool,
) -> Commit {
    if !intact || size != expected || stage_links != 1 {
        Commit::Refuse
    } else if !existing {
        Commit::Create
    } else if superseded && links <= 1 {
        Commit::Reread
    } else if links == 1 {
        Commit::Replace
    } else {
        Commit::Refuse
    }
}

// The lexer supplies the digits and separators after the radix prefix.
#[cfg(verus_keep_ghost)]
verus! {
    pub(crate) open spec fn width(raw: Seq<u8>, n: int) -> int
        recommends 0 <= n <= raw.len()
        decreases n
    {
        if n <= 0 { 0 } else {
            width(raw, n - 1) + if raw[n - 1] == 95 { 0int } else { 1int }
        }
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == width(raw@, raw.len() as int),
))]
pub(crate) fn digit_count(raw: &[u8]) -> usize {
    let mut i = 0;
    let mut digits = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant digits <= i <= raw.len(), digits == width(raw@, i as int),
        decreases raw.len() - i,
    ))]
    while i < raw.len() {
        if raw[i] != 95 {
            // ASCII underscore
            digits += 1;
        }
        i += 1;
    }
    digits
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (digits > 0 && (
        (radix == 2 && digits <= 64) ||
        (radix == 8 && digits <= 21) ||
        (radix == 16 && digits <= 16)
    )),
))]
pub(crate) fn radix_width(radix: u32, digits: usize) -> bool {
    let limit = match radix {
        2 => 64,
        8 => 21,
        16 => 16,
        _ => 0,
    };
    digits != 0 && digits <= limit
}

// Duplicate-key validation is observable only for syntactically complete input.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (forall|i: int| 0 <= i < duplicates.len() ==> #[trigger] duplicates[i]),
))]
pub(crate) fn validation_only(duplicates: &[bool]) -> bool {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= duplicates.len(),
            forall|j: int| 0 <= j < i ==> #[trigger] duplicates[j],
        decreases duplicates.len() - i,
    ))]
    while i < duplicates.len() {
        if !duplicates[i] {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == Action::Unstable) == (first@ != second@),
    (result == Action::Current) == (first@ == second@ && first@ == current@),
    (result == Action::Stale) == (first@ == second@ && first@ != current@ && check),
    (result == Action::Write) == (first@ == second@ && first@ != current@ && !check),
))]
pub(crate) fn decide(first: &[u8], second: &[u8], current: &[u8], check: bool) -> Action {
    if !same(first, second) {
        Action::Unstable
    } else if same(first, current) {
        Action::Current
    } else if check {
        Action::Stale
    } else {
        Action::Write
    }
}

// Run-local wildcard generated sets without a named artifact carry no projection fields.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == ((local && !(generated && unnamed && wildcard)) || (source && generated && named)),
))]
pub(crate) fn projection_fields(
    local: bool,
    source: bool,
    generated: bool,
    unnamed: bool,
    named: bool,
    wildcard: bool,
) -> bool {
    (local && !(generated && unnamed && wildcard)) || (source && generated && named)
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (generated && named && history_free && mode.len() == 6 &&
        forall|i: int| 0 <= i < 6 ==> 48 <= #[trigger] mode[i] <= 55),
))]
pub(crate) fn artifact(generated: bool, named: bool, history_free: bool, mode: &[u8]) -> bool {
    if !generated || !named || !history_free || mode.len() != 6 {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= 6, mode.len() == 6,
            forall|j: int| 0 <= j < i ==> 48 <= #[trigger] mode[j] <= 55,
        decreases 6-i,
    ))]
    while i < 6 {
        if !matches!(mode[i], 48..=55) {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (value.len() > 0 && (65 <= value[0] <= 90 || 97 <= value[0] <= 122) &&
        forall|i: int| 1 <= i < value.len() ==> (65 <= #[trigger] value[i] <= 90 ||
            97 <= value[i] <= 122 || 48 <= value[i] <= 57 || value[i] == 45 || value[i] == 46)),
))]
pub(crate) fn name(value: &[u8]) -> bool {
    if value.is_empty() || !matches!(value[0],65..=90|97..=122) {
        return false;
    }
    let mut i = 1;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant 1 <= i <= value.len(), 65 <= value[0] <= 90 || 97 <= value[0] <= 122,
            forall|j: int| 1 <= j < i ==> (65 <= #[trigger] value[j] <= 90 ||
                97 <= value[j] <= 122 || 48 <= value[j] <= 57 || value[j] == 45 || value[j] == 46),
        decreases value.len() - i,
    ))]
    while i < value.len() {
        if !matches!(value[i],65..=90|97..=122|48..=57|45|46) {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(
    ensures out@ == old(out)@ + bytes@,
))]
fn append(out: &mut Vec<u8>, bytes: &[u8]) {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= bytes.len(), out@ == old(out)@ + bytes@.take(i as int),
        decreases bytes.len()-i,
    ))]
    while i < bytes.len() {
        out.push(bytes[i]);
        #[cfg(verus_keep_ghost)]
        proof! {assert(out@ =~= old(out)@ + bytes@.take(i as int + 1));}
        i += 1;
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(
    ensures out@ == old(out)@ + node@ + " --symlink(".spec_bytes() + kind@
        + ")--> ".spec_bytes() + target@ + "\n".spec_bytes(),
))]
pub(crate) fn link(out: &mut Vec<u8>, node: &[u8], kind: &[u8], target: &[u8]) {
    append(out, node);
    append(out, " --symlink(".as_bytes());
    append(out, kind);
    append(out, ")--> ".as_bytes());
    append(out, target);
    append(out, "\n".as_bytes());
}

#[cfg_attr(verus_keep_ghost, verus_spec(
    ensures out@ == old(out)@ + producer@
        + (if producer@ == "none".spec_bytes() { " --declares--> ".spec_bytes() }
           else { " --produces--> ".spec_bytes() }) + node@ + "\n".spec_bytes()
        + node@ + " --consumed-by--> ".spec_bytes() + consumers@ + "\n".spec_bytes()
        + node@ + " --verified-by--> ".spec_bytes() + verifiers@ + "\n\n".spec_bytes(),
))]
pub(crate) fn edges(
    out: &mut Vec<u8>,
    node: &[u8],
    producer: &[u8],
    consumers: &[u8],
    verifiers: &[u8],
) {
    append(out, producer);
    if same(producer, "none".as_bytes()) {
        append(out, " --declares--> ".as_bytes());
    } else {
        append(out, " --produces--> ".as_bytes());
    }
    append(out, node);
    append(out, "\n".as_bytes());
    append(out, node);
    append(out, " --consumed-by--> ".as_bytes());
    append(out, consumers);
    append(out, "\n".as_bytes());
    append(out, node);
    append(out, " --verified-by--> ".as_bytes());
    append(out, verifiers);
    append(out, "\n\n".as_bytes());
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (bytes.len() > 0 && bytes[bytes.len()-1] == 10 &&
        forall|i: int| 0 <= i < bytes.len() ==> #[trigger] bytes[i] != 13),
))]
pub(crate) fn canonical_lines(bytes: &[u8]) -> bool {
    if bytes.is_empty() || bytes[bytes.len() - 1] != 10 {
        return false;
    }
    let mut left = bytes.len();
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant left <= bytes.len(), forall|j: int| left <= j < bytes.len() ==> #[trigger] bytes[j] != 13,
        decreases left,
    ))]
    while left != 0 {
        left -= 1;
        if bytes[left] == 13 {
            return false;
        }
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result@ == "[".spec_bytes() + pattern@
        + (if except.len() == 0 { Seq::empty() } else { " except ".spec_bytes() + except@ })
        + " | ".spec_bytes() + kind@
        + (if violation { " | residence_violation=true".spec_bytes() } else { Seq::empty() })
        + "]".spec_bytes(),
))]
pub(crate) fn node(pattern: &[u8], except: &[u8], kind: &[u8], violation: bool) -> Vec<u8> {
    let mut out = Vec::new();
    append(&mut out, "[".as_bytes());
    append(&mut out, pattern);
    if !except.is_empty() {
        append(&mut out, " except ".as_bytes());
        append(&mut out, except);
    }
    append(&mut out, " | ".as_bytes());
    append(&mut out, kind);
    if violation {
        append(&mut out, " | residence_violation=true".as_bytes());
    }
    append(&mut out, "]".as_bytes());
    out
}

#[cfg(test)]
mod tests {
    use super::{artifact, decide, name, projection_fields, Action};

    #[test]
    fn decision_preserves_current_and_stale_contract() {
        assert_eq!(decide(b"a", b"b", b"c", true), Action::Unstable);
        assert_eq!(decide(b"a", b"a", b"a", true), Action::Current);
        assert_eq!(decide(b"a", b"a", b"c", true), Action::Stale);
        assert_eq!(decide(b"a", b"a", b"c", false), Action::Write);
    }

    #[test]
    fn projection_metadata_accepts_only_declared_shapes() {
        assert!(projection_fields(true, false, false, false, false, false));
        assert!(projection_fields(false, true, true, false, true, false));
        assert!(!projection_fields(true, true, true, true, false, true));
        assert!(artifact(true, true, true, b"100755"));
        assert!(!artifact(true, true, true, b"10075a"));
        assert!(name(b"FileMapEmitter-1.0"));
        assert!(!name(b"file_map"));
    }
}
