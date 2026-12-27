#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

mod bytes;
use bytes::same;

struct Coordinates<'a> {
    source: &'a [u8],
    producer: &'a [u8],
    record_sha: &'a [u8],
}

#[cfg_attr(verus_keep_ghost, verus_spec(accepted => ensures
    accepted == (protected_dev && repository && from_workflow && upstream_success && same_repository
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
        && from_workflow
        && upstream_success
        && same_repository
        && same(verified.source, published.source)
        && same(verified.producer, published.producer)
        && same(verified.record_sha, published.record_sha)
}

#[cfg_attr(verus_keep_ghost, verus_spec(valid => ensures
    valid == ((value.len() == 64 || (commit && value.len() == 40)) &&
        forall |i:int| 0 <= i < value.len() ==>
          (48 <= #[trigger] value@[i] <= 57 || 97 <= value@[i] <= 102)),
))]
fn valid_id(value: &[u8], commit: bool) -> bool {
    if value.len() != 64 && !(commit && value.len() == 40) {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= value.len(),
            forall|j:int| 0 <= j < i ==> (48 <= #[trigger] value@[j] <= 57 || 97 <= value@[j] <= 102),
        decreases value.len()-i,
    ))]
    while i < value.len() {
        match value[i] {
            48..=57 | 97..=102 => (),
            _ => return false,
        }
        i += 1;
    }
    true
}

#[cfg(not(verus_keep_ghost))]
mod cli {
    use super::*;
    use sha2::{Digest, Sha256};
    use std::{env, fs, path::Path, process::ExitCode};

    #[derive(serde::Deserialize)]
    struct Record {
        source_commit: String,
        producer_commit: String,
    }

    pub(super) fn check(fields: &[String], raw: &[u8]) -> Result<bool, String> {
        let [repository, git_ref, protected, event, upstream_repository, conclusion, source, producer, digest] =
            fields
        else {
            return Err("missing workflow context or expected publication identity".into());
        };
        let expected = Coordinates {
            source: source.as_bytes(),
            producer: producer.as_bytes(),
            record_sha: digest.as_bytes(),
        };
        if !valid_id(expected.source, true)
            || !valid_id(expected.producer, true)
            || !valid_id(expected.record_sha, false)
        {
            return Err("invalid expected publication identity".into());
        }
        // Struct deserialization alone also accepts positional arrays.
        if raw.iter().find(|b| !b.is_ascii_whitespace()) != Some(&b'{') {
            return Err("expected a publication object".into());
        }
        let record: Record =
            serde_json::from_slice(raw).map_err(|e| format!("invalid publication record: {e}"))?;
        let hash = format!("{:x}", Sha256::digest(raw));
        let observed = Coordinates {
            source: record.source_commit.as_bytes(),
            producer: record.producer_commit.as_bytes(),
            record_sha: hash.as_bytes(),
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

    pub(super) fn run() -> Result<bool, String> {
        let fields: Vec<_> = [
            "GITHUB_REPOSITORY",
            "GITHUB_REF",
            "GITHUB_REF_PROTECTED",
            "GITHUB_EVENT_NAME",
            "UPSTREAM_REPO",
            "CONCLUSION",
            "SOURCE",
            "PRODUCER",
            "VERIFIED_RECORD",
        ]
        .into_iter()
        .map(|k| env::var(k).map_err(|_| format!("missing {k}")))
        .collect::<Result<_, _>>()?;
        let dir = env::var_os("ASSETS")
            .filter(|value| !value.is_empty())
            .ok_or("missing ASSETS")?;
        let record = fs::read(Path::new(&dir).join("truth-release-publication.v1.json"))
            .map_err(|e| format!("cannot read publication record: {e}"))?;
        check(&fields, &record)
    }

    pub(super) fn status(result: Result<bool, String>) -> ExitCode {
        match result {
            Ok(true) => {
                println!("Truth publication eligible");
                ExitCode::SUCCESS
            }
            Ok(false) => {
                eprintln!("Truth publication ineligible");
                ExitCode::FAILURE
            }
            Err(error) => {
                eprintln!("{error}");
                ExitCode::from(2)
            }
        }
    }
}

#[cfg(not(verus_keep_ghost))]
fn main() -> std::process::ExitCode {
    cli::status(cli::run())
}

#[cfg(test)]
mod tests {
    use super::*;
    use sha2::{Digest, Sha256};
    use std::process::ExitCode;

    fn check(raw: &[u8], overrides: &[(usize, &str)]) -> ExitCode {
        let repo = "the-omega-institute/trureturing";
        let mut fields = [
            repo,
            "refs/heads/dev",
            "true",
            "workflow_run",
            repo,
            "success",
            &"1".repeat(40),
            &"2".repeat(40),
            &format!("{:x}", Sha256::digest(raw)),
        ]
        .map(str::to_owned);
        for &(index, value) in overrides {
            fields[index] = value.to_owned();
        }
        cli::status(cli::check(&fields, raw))
    }

    fn record() -> String {
        format!(
            r#"{{"source_commit":"{}","producer_commit":"{}","schema":"truth-release-publication.v1"}}"#,
            "1".repeat(40),
            "2".repeat(40)
        )
    }

    #[test]
    fn allow_only_successful_report_workflows() {
        let raw = record();
        for (n, value) in [
            (0, "other/repo"),
            (1, "refs/heads/integration"),
            (2, "false"),
            (3, "schedule"),
            (3, "workflow_dispatch"),
            (3, "push"),
            (4, "other/repo"),
            (5, "failure"),
        ] {
            assert_eq!(check(raw.as_bytes(), &[(n, value)]), ExitCode::FAILURE);
        }
        assert_eq!(check(raw.as_bytes(), &[]), ExitCode::SUCCESS);
    }
    #[test]
    fn require_independent_coordinates_and_measure_exact_bytes() {
        let raw = record();
        for (n, value) in [
            (6, "0".repeat(40)),
            (7, "0".repeat(40)),
            (8, "0".repeat(64)),
        ] {
            assert_eq!(check(raw.as_bytes(), &[(n, &value)]), ExitCode::FAILURE);
        }
        for (n, value) in [
            (6, "A".repeat(40)),
            (7, "2".repeat(39)),
            (8, "0".repeat(40)),
            (8, String::new()),
        ] {
            assert_eq!(check(raw.as_bytes(), &[(n, &value)]), ExitCode::from(2));
        }
        let hash = format!("{:x}", Sha256::digest(raw.as_bytes()));
        let changed = format!("{raw}\n");
        assert_eq!(check(changed.as_bytes(), &[(8, &hash)]), ExitCode::FAILURE);
        assert_eq!(check(changed.as_bytes(), &[]), ExitCode::SUCCESS);
    }
    #[test]
    fn reject_ambiguous_or_missing_record_fields() {
        for raw in [
            String::new(),
            "{}".to_owned(),
            format!(r#"["{}","{}"]"#, "1".repeat(40), "2".repeat(40)),
            record().replacen('{', r#"{"source_commit":"x","#, 1),
            record().replacen('{', r#"{"producer_commit":"x","#, 1),
        ] {
            assert_eq!(check(raw.as_bytes(), &[]), ExitCode::from(2));
        }
    }
}
