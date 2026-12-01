#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

/// Compare the independently requested digest with the verified pack manifest.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == (requested.len() == 64 && actual.len() == 64 &&
        forall|i: int| 0 <= i < 64 ==> (#[trigger] requested[i]) == actual[i] &&
            ((48 <= requested[i] <= 57) || (97 <= requested[i] <= 102))),
))]
fn same_digest(requested: &[u8], actual: &[u8]) -> bool {
    if requested.len() != 64 || actual.len() != 64 {
        return false;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= 64, requested.len() == 64, actual.len() == 64,
            forall|j: int| 0 <= j < i ==> (#[trigger] requested[j]) == actual[j] &&
                ((48 <= requested[j] <= 57) || (97 <= requested[j] <= 102)),
        decreases 64 - i,
    ))]
    while i < 64 {
        let byte = requested[i];
        if byte != actual[i] || !((48 <= byte && byte <= 57) || (97 <= byte && byte <= 102)) {
            return false;
        }
        i += 1;
    }
    true
}

#[cfg(not(verus_keep_ghost))]
mod native {
    use super::same_digest;
    use std::{
        env, fs,
        path::{Path, PathBuf},
        process::{Command, ExitCode},
    };

    const ASSET: &str = "scribe-resources.zip";
    type Failure = (u8, String);

    fn io(error: std::io::Error) -> Failure {
        (1, error.to_string())
    }

    fn observed_digest(report: &str) -> Option<&str> {
        let summary = report
            .trim_end()
            .strip_prefix("resources verify: entries=")?;
        let (count, digest) = summary.split_once(" totalSha256=")?;
        count.parse::<u64>().ok()?;
        Some(digest)
    }

    fn verify(dll: &str, requested: &str, path: &Path) -> Result<String, Failure> {
        let output = Command::new("dotnet")
            .args([dll, "resources", "verify", "--pack"])
            .arg(path)
            .output()
            .map_err(io)?;
        if !output.status.success() {
            return Err((
                output
                    .status
                    .code()
                    .and_then(|n| u8::try_from(n).ok())
                    .unwrap_or(1),
                String::from_utf8_lossy(&output.stderr).into_owned(),
            ));
        }
        let summary = std::str::from_utf8(&output.stdout).map_err(|e| (1, e.to_string()))?;
        let actual =
            observed_digest(summary).ok_or((1, "Missing verified manifest digest".into()))?;
        if !same_digest(requested.as_bytes(), actual.as_bytes()) {
            return Err((
                1,
                format!("DigestMismatch: expected={requested} actual={actual}"),
            ));
        }
        Ok(summary.to_owned())
    }

    fn release_name(value: &str) -> bool {
        !value.is_empty()
            && value != "."
            && value != ".."
            && value
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-' | b'_'))
    }

    fn fetch(dll: &str, digest: &str, args: &[String]) -> Result<(), Failure> {
        if !same_digest(digest.as_bytes(), digest.as_bytes()) {
            return Err((
                2,
                "InvalidDigest: requires 64 lowercase hexadecimal characters".into(),
            ));
        }
        let mut prefix = None;
        let mut destination = None;
        for pair in args.chunks(2) {
            match pair {
                [opt, val] if opt == "--prefix" && !val.is_empty() && prefix.is_none() => {
                    prefix = Some(val.as_str())
                }
                [opt, val] if opt == "--out" && !val.is_empty() && destination.is_none() => {
                    destination = Some(val.as_str())
                }
                _ => {
                    return Err((
                        2,
                        "Expected --prefix NAME or --out DIRECTORY once each".into(),
                    ))
                }
            }
        }
        let prefix = prefix.unwrap_or("scribe-resources");
        if !release_name(prefix)
            || !prefix.as_bytes()[0].is_ascii_alphanumeric()
            || prefix.contains("..")
        {
            return Err((2, "InvalidPrefix".into()));
        }
        let repo = ["SCRIBE_RELEASE_REPO", "GITHUB_REPOSITORY"]
            .iter()
            .find_map(|name| env::var(name).ok().filter(|v| !v.is_empty()))
            .unwrap_or_else(|| "the-omega-institute/trureturing".into());
        if !repo
            .split_once('/')
            .is_some_and(|(owner, project)| release_name(owner) && release_name(project))
        {
            return Err((2, "InvalidRepositoryName: requires OWNER/REPO".into()));
        }
        let directory = destination
            .map(PathBuf::from)
            .unwrap_or_else(|| Path::new("Generated/scribe-resources").join(digest));
        let pack = directory.join(ASSET);
        if pack.is_file() {
            print!("{}", verify(dll, digest, &pack)?);
        } else {
            fs::create_dir_all(&directory).map_err(io)?;
            let executable = env::current_exe().map_err(io)?;
            // The caller's private scratch directory holds the callback and its status.
            let status_path = executable.with_file_name("pack-verifier-status");
            let result = Command::new("chrono-distribution")
                .args([
                    "fetch-published",
                    "--repository",
                    &repo,
                    "--tag",
                    &format!("{prefix}-{digest}"),
                    "--asset",
                    ASSET,
                    "--output",
                ])
                .arg(&pack)
                .arg("--")
                .arg(&executable)
                .args(["verify", dll, digest])
                .arg(&status_path)
                .stdout(std::process::Stdio::null())
                .status()
                .map_err(io)?;
            if !result.success() {
                let code = match fs::read_to_string(&status_path) {
                    Ok(record) => record.parse::<u8>().unwrap_or(1),
                    Err(e) if e.kind() == std::io::ErrorKind::NotFound => 1,
                    Err(e) => return Err(io(e)),
                };
                return Err((code, format!("FetchFailed: {prefix}-{digest}")));
            }
            print!("{}", fs::read_to_string(&status_path).map_err(io)?);
        }
        let directory = directory.canonicalize().map_err(io)?;
        println!(
            "SCRIBE_RELEASE fetched file={} digest={digest}",
            directory.join(ASSET).display()
        );
        Ok(())
    }

    pub fn run() -> ExitCode {
        let args: Vec<_> = env::args().skip(1).collect();
        let result = match args.as_slice() {
            [mode, dll, digest, status, path] if mode == "verify" => {
                match verify(dll, digest, Path::new(path)) {
                    Ok(summary) => fs::write(status, summary).map_err(io),
                    Err((code, reason)) => fs::write(status, code.to_string())
                        .map_err(io)
                        .and(Err((code, reason))),
                }
            }
            [mode, dll, digest, options @ ..] if mode == "fetch" => fetch(dll, digest, options),
            _ => Err((
                2,
                "Usage: trureturing-scribe-fetch HEX64 [--prefix NAME] [--out DIRECTORY]".into(),
            )),
        };
        match result {
            Ok(()) => ExitCode::SUCCESS,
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
        fn only_the_canonical_verified_summary_binds_the_requested_digest() {
            let digest = "ab".repeat(32);
            let report = format!("resources verify: entries=0 totalSha256={digest}\n");
            assert_eq!(observed_digest(&report), Some(digest.as_str()));
            assert!(same_digest(digest.as_bytes(), digest.as_bytes()));
            assert!(!same_digest(digest.as_bytes(), "ba".repeat(32).as_bytes()));
            assert!(!same_digest(
                digest.to_uppercase().as_bytes(),
                digest.to_uppercase().as_bytes()
            ));
            assert!(observed_digest(&format!("{report}{report}"))
                .is_some_and(|s| !same_digest(digest.as_bytes(), s.as_bytes())));
            assert!(
                observed_digest(&format!("resources pack: entries=0 totalSha256={digest}"))
                    .is_none()
            );
        }
    }
}

#[cfg(not(verus_keep_ghost))]
fn main() -> std::process::ExitCode {
    native::run()
}
