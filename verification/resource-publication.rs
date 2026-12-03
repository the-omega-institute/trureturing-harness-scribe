#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures result == (
    expected.len() == observed.len() &&
    forall|i:int| 0 <= i < expected.len() ==> (#[trigger] expected[i]) == observed[i]),
))]
fn same_tag(expected: &[u8], observed: &[u8]) -> bool {
    if expected.len() != observed.len() {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= expected.len(), expected.len() == observed.len(),
            forall|j:int| 0 <= j < i ==> (#[trigger] expected[j]) == observed[j],
        decreases expected.len() - i,
    ))]
    while i < expected.len() {
        if expected[i] != observed[i] {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg_attr(verus_keep_ghost, verus_spec(copy => ensures
    if verification {
        copy.0@ == "verification pack"@ &&
        copy.1@ == "This pack verifies Scribe publication and download."@
    } else {
        copy.0@ == "resource pack"@ &&
        copy.1@ == "This pack contains verified Scribe resources."@
    },
))]
fn page_copy(verification: bool) -> (&'static str, &'static str) {
    if verification {
        (
            "verification pack",
            "This pack verifies Scribe publication and download.",
        )
    } else {
        (
            "resource pack",
            "This pack contains verified Scribe resources.",
        )
    }
}

#[cfg(not(verus_keep_ghost))]
mod native {
    use super::{page_copy, same_tag};
    use std::{
        env,
        fs::OpenOptions,
        io::Write,
        path::Path,
        process::{Command, ExitCode},
    };

    type Failure = (u8, String);

    fn hex(value: &str, length: usize) -> bool {
        value.len() == length
            && value
                .bytes()
                .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
    }

    fn name(value: &str) -> bool {
        !value.is_empty()
            && value
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'.' | b'-'))
    }

    fn text(mut command: Command) -> Result<String, Failure> {
        let output = command.output().map_err(|e| (1, e.to_string()))?;
        if !output.status.success() {
            return Err((
                output
                    .status
                    .code()
                    .and_then(|n| u8::try_from(n).ok())
                    .unwrap_or(1),
                format!(
                    "{}{}",
                    String::from_utf8_lossy(&output.stdout),
                    String::from_utf8_lossy(&output.stderr)
                ),
            ));
        }
        String::from_utf8(output.stdout).map_err(|e| (1, e.to_string()))
    }

    fn resource_digest(report: &str) -> Result<&str, Failure> {
        let mut records = report
            .lines()
            .filter_map(|l| l.strip_prefix("resources verify-release: entries="));
        let parsed = records.next().and_then(|s| s.split_once(" totalSha256="));
        if let Some((count, digest)) = parsed {
            if records.next().is_none() && count.parse::<u64>().is_ok() && hex(digest, 64) {
                return Ok(digest);
            }
        }
        Err((
            1,
            "Missing or ambiguous verified resource release digest".into(),
        ))
    }

    fn outcome<'a>(report: &'a str, tag: &str) -> Result<&'a str, Failure> {
        if let Some((action, observed)) = report.trim_end_matches(['\r', '\n']).split_once(' ') {
            if matches!(action, "reused" | "published")
                && same_tag(tag.as_bytes(), observed.as_bytes())
            {
                return Ok(action);
            }
        }
        Err((
            1,
            "The publication receipt does not match the requested tag".into(),
        ))
    }

    fn publish(component: &Path, args: &[String]) -> Result<u8, Failure> {
        let (update_page, args) = match args {
            [flag, rest @ ..] if flag == "--release-page" => (true, rest),
            _ => (false, args),
        };
        let mut prefix = None;
        let mut target = None;
        let mut branch_output = None;
        let events = env::var_os("SCRIBE_RELEASE_EVENTS");
        for pair in args.chunks(2) {
            match pair {
                [option, value]
                    if option == "--prefix" && prefix.is_none() && !value.is_empty() =>
                {
                    prefix = Some(value.as_str())
                }
                [option, value]
                    if option == "--target" && target.is_none() && !value.is_empty() =>
                {
                    if !hex(value, 40) {
                        return Err((2, "InvalidTarget: requires a full commit SHA".into()));
                    }
                    target = Some(value.as_str())
                }
                [option, branch] if option == "--verification-branch" && target.is_none() && !branch.is_empty() => {
                    branch_output = Some(env::var_os("GITHUB_OUTPUT")
                        .filter(|s| !s.is_empty() && events.as_ref().is_some_and(|e| !e.is_empty()))
                        .ok_or((2, "A verification branch requires SCRIBE_RELEASE_EVENTS and GITHUB_OUTPUT".into()))?);
                    target = Some(branch.as_str())
                }
                _ => {
                    return Err((
                        2,
                        "Expected --target COMMIT or --verification-branch BRANCH, and optional --prefix NAME".into(),
                    ))
                }
            }
        }
        let prefix = prefix.unwrap_or("scribe-resources");
        if !name(prefix) || !prefix.as_bytes()[0].is_ascii_alphanumeric() || prefix.contains("..") {
            return Err((2, "InvalidPrefix".into()));
        }
        let target = target.ok_or((2, "Missing publication target".into()))?;
        let repo = ["SCRIBE_RELEASE_REPO", "GITHUB_REPOSITORY"]
            .iter()
            .find_map(|k| env::var(k).ok().filter(|s| !s.is_empty()))
            .unwrap_or_else(|| "the-omega-institute/trureturing".into());
        if !repo
            .split_once('/')
            .is_some_and(|(owner, project)| name(owner) && name(project))
        {
            return Err((2, "InvalidRepositoryName".into()));
        }

        let mut build = Command::new(component.join("bin/trureturing-scribe"));
        build.arg("release");
        let report = text(build)?;
        let digest = resource_digest(&report)?;
        print!("{report}");
        let tag = format!("{prefix}-{digest}");
        let directory = Path::new("Generated/scribe-release");
        let mut command = Command::new("chrono-host-release");
        command.arg("publish-assets");
        let verification = branch_output.is_some();
        if let Some(events) = events {
            command.arg("--events").arg(events);
        }
        if let Some(path) = branch_output {
            command.arg("--branch-target-output").arg(path);
        }
        command
            .args([&repo, &tag, target])
            .arg(directory.join("scribe-resources.zip"))
            .arg(directory.join("StrataLint.Scribe.ResourceBundle.dll"))
            .args(["--", "dotnet"])
            .arg(
                component.join("tools/StrataLint.Scribe/bin/Release/net10.0/StrataLint.Scribe.dll"),
            )
            .args([
                "resources",
                "verify-release",
                "--dir",
                "{dir}",
                "--total-sha256",
                digest,
            ]);
        let reply = text(command)?;
        let action = outcome(&reply, &tag)?;
        if let Some(path) =
            env::var_os("GITHUB_OUTPUT").filter(|path| !update_page || !path.is_empty())
        {
            let mut output = OpenOptions::new()
                .append(true)
                .open(path)
                .map_err(|e| (1, format!("Cannot open GitHub step output: {e}")))?;
            writeln!(output, "digest={digest}")
                .map_err(|e| (1, format!("Cannot write GitHub step output: {e}")))?;
        }
        println!("SCRIBE_RELEASE {action} tag={tag} digest={digest}");
        if update_page {
            let (label, description) = page_copy(verification);
            let title = format!("Scribe {label} · {}", &digest[..8]);
            let intro = format!(
                "{description} [Download the latest Truth snapshot and DAG](https://github.com/{repo}/releases/latest)."
            );
            let status = Command::new("chrono-host-release")
                .args(["update-release-page", &repo, &tag, &title, &intro])
                .status()
                .map_err(|error| (1, error.to_string()))?;
            return Ok(status
                .code()
                .and_then(|n| u8::try_from(n).ok())
                .unwrap_or(1));
        }
        Ok(0)
    }

    pub fn run() -> ExitCode {
        let args: Vec<_> = env::args().skip(1).collect();
        let result = match args.split_first() {
            Some((component, options)) => publish(Path::new(component), options),
            None => Err((2, "Missing installed component root".into())),
        };
        match result {
            Ok(code) => code.into(),
            Err((code, reason)) => {
                eprintln!("{reason}");
                code.into()
            }
        }
    }

    #[cfg(test)]
    mod tests {
        use super::*;
        #[test]
        fn receipt_requires_the_complete_requested_tag_and_known_action() {
            assert_eq!(
                outcome("published pack-abc\n", "pack-abc").unwrap(),
                "published"
            );
            assert_eq!(outcome("reused pack-abc\n", "pack-abc").unwrap(), "reused");
            for bad in [
                "published pack-ab",
                "published pack-abc-2",
                "draft pack-abc",
                "reused pack-abc\npublished pack-abc",
            ] {
                assert!(outcome(bad, "pack-abc").is_err());
            }
        }
        #[test]
        fn only_the_verified_resource_pair_names_the_release() {
            let sha = "ab".repeat(32);
            let line = format!("resources verify-release: entries=7 totalSha256={sha}\n");
            assert_eq!(resource_digest(&line).unwrap(), sha);
            assert!(resource_digest(&format!("{line}{line}")).is_err());
            assert!(resource_digest(&line.replace("verify-release", "release")).is_err());
            assert!(resource_digest(&line.replace("entries=7", "entries=unparsed")).is_err());
            assert!(resource_digest(&line.replace(&sha, &sha.to_uppercase())).is_err());
        }
    }
}

#[cfg(not(verus_keep_ghost))]
fn main() -> std::process::ExitCode {
    native::run()
}
