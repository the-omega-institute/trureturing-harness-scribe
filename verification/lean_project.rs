//! Installed Lean producer identity. The archive records the original producer,
//! even when a different repository distributes the runtime.
use crate::bytes::same;
#[cfg(verus_keep_ghost)]
use vstd::prelude::*;
#[cfg(verus_keep_ghost)]
use vstd::string::StringSliceAdditionalSpecFns;

#[cfg(verus_keep_ghost)]
verus! {
    spec fn white(c: u16) -> bool {
        (9 <= c <= 13) || c == 32 || c == 133 || c == 160 || c == 5760
            || (8192 <= c <= 8202) || c == 8232 || c == 8233 || c == 8239
            || c == 8287 || c == 12288
    }

    spec fn lower_hex(c: u8) -> bool {
        (48 <= c <= 57) || (97 <= c <= 102)
    }
}

// String.IsNullOrWhiteSpace uses Unicode White_Space over UTF-16 code units.
#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (exists|j: int| 0 <= j < sdk.len() && !white(#[trigger] sdk@[j])),
))]
fn nonblank(sdk: &[u16]) -> bool {
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= sdk.len(),
            forall|j: int| 0 <= j < i ==> white(#[trigger] sdk@[j]),
        decreases sdk.len() - i,
    ))]
    while i < sdk.len() {
        let c = sdk[i];
        if !((9 <= c && c <= 13)
            || c == 32
            || c == 133
            || c == 160
            || c == 5760
            || (8192 <= c && c <= 8202)
            || c == 8232
            || c == 8233
            || c == 8239
            || c == 8287
            || c == 12288)
        {
            return true;
        }
        i += 1;
    }
    false
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == (revision.len() == 40 && forall|j: int| 0 <= j < revision.len() ==>
        lower_hex(#[trigger] revision@[j])),
))]
fn revision_id(revision: &[u8]) -> bool {
    if revision.len() != 40 {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= revision.len(),
            forall|j: int| 0 <= j < i ==> lower_hex(#[trigger] revision@[j]),
        decreases revision.len() - i,
    ))]
    while i < revision.len() {
        let c = revision[i];
        if !((0x30 <= c && c <= 0x39) || (0x61 <= c && c <= 0x66)) {
            return false;
        }
        i += 1;
    }
    true
}

enum Observation<'a> {
    Digest(&'a [u8], &'a [u8]),
    Origin(&'a [u8], Vec<u16>, &'a [u8], &'a [u8]),
}

#[cfg_attr(verus_keep_ghost, verus_spec(ok => ensures
    ok == match observation {
        Observation::Digest(expected, actual) => expected@ == actual@,
        Observation::Origin(project, sdk, source, revision) =>
            project@ == "tools/StrataLint.Lean/StrataLint.Lean.csproj".spec_bytes()
            && (exists|j: int| 0 <= j < sdk.len() && !white(#[trigger] sdk@[j]))
            && source@ == "https://github.com/the-omega-institute/trureturing-tools.git".spec_bytes()
            && revision.len() == 40
            && (forall|j: int| 0 <= j < revision.len() ==> lower_hex(#[trigger] revision@[j])),
    },
))]
fn accepts(observation: &Observation) -> bool {
    match observation {
        Observation::Digest(expected, actual) => same(expected, actual),
        Observation::Origin(project, sdk, source, revision) => {
            same(
                project,
                "tools/StrataLint.Lean/StrataLint.Lean.csproj".as_bytes(),
            ) && nonblank(sdk.as_slice())
                && same(
                    source,
                    "https://github.com/the-omega-institute/trureturing-tools.git".as_bytes(),
                )
                && revision_id(revision)
        }
    }
}

// Each UTF-8 field has a four-byte little-endian length. Arguments cannot
// transport embedded NULs or arbitrarily long SDK names.
#[cfg_attr(verus_keep_ghost, verifier::external)]
fn field<'a>(input: &mut &'a [u8]) -> Result<&'a [u8], &'static str> {
    let (len, body) = input
        .split_first_chunk::<4>()
        .ok_or("missing field length")?;
    let (value, rest) = body
        .split_at_checked(u32::from_le_bytes(*len) as usize)
        .ok_or("truncated field")?;
    *input = rest;
    Ok(value)
}

#[cfg_attr(verus_keep_ghost, verifier::external)]
pub(crate) fn check(mode: &str, mut input: &[u8]) -> Result<bool, &'static str> {
    let first = field(&mut input)?;
    let second = field(&mut input)?;
    let observation = match mode {
        "lean-digest" => Observation::Digest(first, second),
        "lean-origin" => {
            let sdk: Vec<_> = std::str::from_utf8(second)
                .map_err(|_| "invalid SDK encoding")?
                .encode_utf16()
                .collect();
            Observation::Origin(first, sdk, field(&mut input)?, field(&mut input)?)
        }
        _ => return Err("unknown Lean identity operation"),
    };
    if !input.is_empty() {
        return Err("trailing identity bytes");
    }
    Ok(accepts(&observation))
}

#[cfg(all(test, not(verus_keep_ghost)))]
mod tests {
    use super::*;

    const RECORD: [&str; 4] = [
        "tools/StrataLint.Lean/StrataLint.Lean.csproj",
        "10.0.103",
        "https://github.com/the-omega-institute/trureturing-tools.git",
        "46ede580147cee8cf0cf0f717e274ee7b7e017a7",
    ];
    const DIGEST: &str = "00e52cd888f2844ac5219e6141f4ab08e4c420f5b061a3b0671483183abaa795";

    fn request(values: &[&str]) -> Vec<u8> {
        let mut body = Vec::new();
        for value in values {
            body.extend((value.len() as u32).to_le_bytes());
            body.extend(value.as_bytes());
        }
        body
    }

    #[test]
    fn provenance_digest_is_compared_verbatim() {
        for registered in [DIGEST, &DIGEST.to_uppercase(), &DIGEST[..63], ""] {
            assert_eq!(
                check("lean-digest", &request(&[registered, DIGEST])),
                Ok(registered == DIGEST)
            );
        }
    }

    #[test]
    fn identity_is_the_original_producer_not_the_distributor() {
        assert_eq!(check("lean-origin", &request(&RECORD)), Ok(true));
        for (field, value) in [
            (0, "tools/StrataLint.Lean/stratalint.lean.csproj"),
            (1, "\t\n\u{b}\u{c}\r \u{85}\u{a0}\u{1680}\u{2000}\u{2001}\u{2002}\u{2003}\u{2004}\u{2005}\u{2006}\u{2007}\u{2008}\u{2009}\u{200a}\u{2028}\u{2029}\u{202f}\u{205f}\u{3000}"),
            (2, "https://github.com/the-omega-institute/trureturing-harness-lean.git"),
            (2, RECORD[2].trim_end_matches(".git")),
            (3, &RECORD[3][1..]),
            (3, "46ede580147cee8cf0cf0f717e274ee7b7e017a70"),
            (3, "46ede580147cee8cf0cf0f717e274ee7b7e017A7"),
            (3, "46ede580147cee8cf0cf0f717e274ee7b7e017ag"),
        ] {
            let mut fields = RECORD;
            fields[field] = value;
            assert_eq!(check("lean-origin", &request(&fields)), Ok(false));
        }
        for i in 0..4 {
            let mut fields = RECORD;
            fields[i] = "";
            assert_eq!(check("lean-origin", &request(&fields)), Ok(false));
        }
    }

    #[test]
    fn registration_binds_the_record_without_pinning_one_sdk_or_revision() {
        for sdk in ["\0", " \u{200b} ", "🛠", "\u{feff}", &"x".repeat(150_000)] {
            let fields = [
                RECORD[0],
                sdk,
                RECORD[2],
                "0123456789abcdef0123456789abcdef01234567",
            ];
            assert_eq!(check("lean-origin", &request(&fields)), Ok(true));
        }
    }

    #[test]
    fn framing_errors_are_distinct_from_identity_rejection() {
        let mut frame = request(&RECORD);
        for length in 0..frame.len() {
            assert!(check("lean-origin", &frame[..length]).is_err());
        }
        assert!(check("lean-digest", &frame).is_err());
        assert!(check("unknown", &frame).is_err());
        frame[4 + RECORD[0].len() + 4] = 0xff;
        assert!(check("lean-origin", &frame).is_err());
        assert!(check("lean-digest", &u32::MAX.to_le_bytes()).is_err());
    }
}
