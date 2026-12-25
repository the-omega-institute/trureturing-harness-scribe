#![cfg_attr(verus_keep_ghost, feature(proc_macro_hygiene))]

#[cfg(verus_keep_ghost)]
use vstd::prelude::*;

mod bytes;
mod structure;

#[cfg(verus_keep_ghost)]
verus! {
    spec fn digest(value: &[u8]) -> bool {
        value.len() == 64 && forall|i: int| 0 <= i < 64 ==>
            (48 <= #[trigger] value[i] <= 57 || 97 <= value[i] <= 102)
    }

    spec fn matching_digest(left: &[u8], right: &[u8]) -> bool {
        left@ == right@ && digest(left)
    }
}

/// Compare payload, ordered manifest and independently requested SHA-256 digests.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    result == matching_digest(requested, actual),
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
        if byte != actual[i] || !matches!(byte, 48..=57 | 97..=102) {
            return false;
        }
        i += 1;
    }
    #[cfg(verus_keep_ghost)]
    proof! { assert(requested@ =~= actual@); }
    true
}

// Each observation belongs to a different stage of one reader exchange.
struct Observation<'a> {
    count: usize,
    total: &'a [u8],
}

#[cfg_attr(test, derive(Debug, PartialEq))]
enum Agreement {
    BadSummary,
    InconsistentStructure,
    Accepted,
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn agrees(left: &Observation, right: &Observation) -> bool {
        left.count == right.count && matching_digest(left.total, right.total)
    }

    spec fn reported(reader: &Observation, summary: Option<&Observation>) -> bool {
        match summary {
            Some(report) => agrees(reader, report),
            None => false,
        }
    }
}

// The payload report must match the required names, physical members,
// acknowledged digests and verified total before reconciling structure.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == Agreement::BadSummary) ==
        (present != reader.count || digests != reader.count || !reported(reader, summary)),
    (result == Agreement::InconsistentStructure) ==
        (present == reader.count && digests == reader.count && reported(reader, summary)
            && !agrees(structure, reader)),
    (result == Agreement::Accepted) ==
        (present == reader.count && digests == reader.count && reported(reader, summary)
            && agrees(structure, reader)),
))]
fn reconcile(
    structure: &Observation,
    reader: &Observation,
    present: usize,
    digests: usize,
    summary: Option<&Observation>,
) -> Agreement {
    let Some(summary) = summary else {
        return Agreement::BadSummary;
    };
    if present != reader.count
        || digests != reader.count
        || summary.count != reader.count
        || !same_digest(reader.total, summary.total)
    {
        Agreement::BadSummary
    } else if structure.count != reader.count || !same_digest(structure.total, reader.total) {
        Agreement::InconsistentStructure
    } else {
        Agreement::Accepted
    }
}

enum DigestPair {
    Invalid,
    Mismatch,
    Match,
}

// Only two well-formed values at the expected slot can elicit a mismatch
// reply. An invalid frame closes the pipe without replying.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == DigestPair::Invalid) == (!digest(declared) || !digest(observed)),
    (result == DigestPair::Mismatch) ==
        (digest(declared) && digest(observed) && declared@ != observed@),
    (result == DigestPair::Match) == matching_digest(declared, observed),
))]
fn digest_pair(declared: &[u8], observed: &[u8]) -> DigestPair {
    if same_digest(declared, observed) {
        DigestPair::Match
    } else if same_digest(declared, declared) && same_digest(observed, observed) {
        DigestPair::Mismatch
    } else {
        DigestPair::Invalid
    }
}

#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == DigestPair::Invalid) == (slot != next || !digest(declared) || !digest(observed)),
    (result == DigestPair::Mismatch) ==
        (slot == next && digest(declared) && digest(observed) && declared@ != observed@),
    (result == DigestPair::Match) == (slot == next && matching_digest(declared, observed)),
))]
fn entry_pair(next: usize, slot: usize, declared: &[u8], observed: &[u8]) -> DigestPair {
    if next == slot {
        digest_pair(declared, observed)
    } else {
        DigestPair::Invalid
    }
}

/// Only a successful install paired with this request's verified summary
/// can succeed. A failing transport can preserve a verifier's rejection.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    (result == 0) == (installed && rejection == 0 && matching_digest(requested, observed)),
    !installed && rejection != 0 ==> result == rejection,
    !installed && rejection == 0 ==> result == 1,
))]
fn fetch_status(installed: bool, requested: &[u8], observed: &[u8], rejection: u8) -> u8 {
    if !installed && rejection != 0 {
        rejection
    } else if installed && rejection == 0 && same_digest(requested, observed) {
        0
    } else {
        1
    }
}

enum Membership {
    Complete,
    Missing(usize),
    Extra(usize),
}

#[cfg(verus_keep_ghost)]
verus! {
    spec fn ordered_difference(count: usize, archive: Seq<usize>, result: Membership) -> bool {
        match result {
            Membership::Missing(i) => i < count && !archive.contains(i)
                && forall|j: usize| j < i ==> archive.contains(j),
            Membership::Extra(i) => i < archive.len() && archive[i as int] >= count
                && (forall|j: int| 0 <= j < i ==> archive[j] < count)
                && (forall|j: usize| j < count ==> archive.contains(j)),
            Membership::Complete =>
                (forall|j: usize| j < count ==> archive.contains(j))
                && (forall|j: int| 0 <= j < archive.len() ==> archive[j] < count),
        }
    }
}

/// Manifest identities are 0..count, in declaration order. An archive path
/// outside the manifest gets the sentinel count.
#[cfg_attr(verus_keep_ghost, verus_spec(result => ensures
    ordered_difference(count, archive@, result),
))]
fn membership(count: usize, archive: &[usize]) -> Membership {
    let mut seen = Vec::<bool>::new();
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant seen.len() <= count,
            forall|j: int| 0 <= j < seen.len() ==> !seen@[j],
        decreases count - seen.len(),
    ))]
    while seen.len() < count {
        seen.push(false);
    }
    let mut k = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant k <= archive.len(), seen.len() == count,
            forall|j: usize| j < count ==> (#[trigger] seen@[j as int]) ==
                (exists|p: int| 0 <= p < k && archive@[p] == j),
        decreases archive.len() - k,
    ))]
    while k < archive.len() {
        let id = archive[k];
        if id < count {
            seen[id] = true;
        }
        k += 1;
    }
    let mut i = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant i <= count, seen.len() == count,
            forall|j: usize| j < count ==> (#[trigger] seen@[j as int]) == archive@.contains(j),
            forall|j: usize| j < i ==> archive@.contains(j),
        decreases count - i,
    ))]
    while i < count {
        if !seen[i] {
            return Membership::Missing(i);
        }
        i += 1;
    }
    let mut p = 0;
    #[cfg_attr(verus_keep_ghost, verus_spec(
        invariant p <= archive.len(),
            forall|j: usize| j < count ==> archive@.contains(j),
            forall|j: int| 0 <= j < p ==> archive@[j] < count,
        decreases archive.len() - p,
    ))]
    while p < archive.len() {
        if archive[p] >= count {
            return Membership::Extra(p);
        }
        p += 1;
    }
    Membership::Complete
}

// Check physical identity before set difference. Distinct extras share the
// manifest sentinel but retain separate IDs in the physical sequence.
#[cfg_attr(verus_keep_ghost, verus_spec(result =>
    requires physical.len() == archive.len(),
    ensures match result {
        Err(i) => i < physical.len() && !structure::fresh(physical@, i as int)
            && forall|j: int| 0 <= j < i ==> #[trigger] structure::fresh(physical@, j),
        Ok(decision) => ordered_difference(count, archive@, decision)
            && forall|j: int| 0 <= j < physical.len() ==> #[trigger] structure::fresh(physical@, j),
    },
))]
fn member_decision(
    count: usize,
    physical: &[usize],
    archive: &[usize],
) -> Result<Membership, usize> {
    structure::unique_ids(physical)?;
    Ok(membership(count, archive))
}

#[cfg(not(verus_keep_ghost))]
mod native {
    use super::structure::{unique_ids, wire::slots};
    use super::{
        digest_pair, entry_pair, fetch_status, member_decision, reconcile, same_digest, Agreement,
        DigestPair, Membership, Observation,
    };
    use std::{
        collections::HashMap,
        env, fs,
        io::{BufRead, BufReader, Read, Write},
        os::{fd::AsRawFd, unix::process::CommandExt},
        path::{Path, PathBuf},
        process::{Command, ExitCode, Stdio},
    };

    const COMMAND: &str = "trureturing-scribe-fetch";
    const ASSET: &str = "scribe-resources.zip";
    type Failure = (u8, String);

    fn io(error: std::io::Error) -> Failure {
        (1, error.to_string())
    }

    fn reader_identity(report: &[u8]) -> Option<&str> {
        let name = std::str::from_utf8(report).ok()?.strip_suffix('\n')?;
        let name = name.strip_suffix('\r').unwrap_or(name);
        // An ASCII namespace-qualified type name can be embedded in JSON as written.
        if !name.contains('.') {
            return None;
        }
        name.split('.')
            .all(|part| {
                let mut bytes = part.bytes();
                bytes
                    .next()
                    .is_some_and(|byte| byte.is_ascii_alphabetic() || byte == b'_')
                    && bytes.all(|byte| byte.is_ascii_alphanumeric() || byte == b'_')
            })
            .then_some(name)
    }

    fn filemap_actors_json(
        code: Option<i32>,
        stdout: &[u8],
        stderr: &[u8],
    ) -> Result<String, Failure> {
        if code != Some(0) {
            let diagnostic = String::from_utf8_lossy(stderr);
            // Older Scribe readers return their resource-command usage for this option.
            if code == Some(2)
                && stdout.is_empty()
                && diagnostic.starts_with(
                    "usage: resources pack --out <file> | resources verify --pack <file>",
                )
            {
                return Err((
                    3,
                    "UnsupportedFilemapReader: resources --filemap-reader".into(),
                ));
            }
            return Err((
                1,
                format!(
                    "FilemapActorsFailed: reader exit {code:?}: {}",
                    diagnostic.trim_end()
                ),
            ));
        }
        let reader = reader_identity(stdout).ok_or((
            4,
            "MalformedFilemapReader: expected one qualified type name".into(),
        ))?;
        Ok(format!(
            r#"{{"producer":"{COMMAND}","packVerifier":"{reader}"}}"#
        ))
    }

    fn filemap_actors(dll: &str) -> Result<(), Failure> {
        let output = Command::new("dotnet")
            .args([dll, "resources", "--filemap-reader"])
            .output()
            .map_err(|error| (1, format!("FilemapActorsFailed: {error}")))?;
        println!(
            "{}",
            filemap_actors_json(output.status.code(), &output.stdout, &output.stderr)?
        );
        Ok(())
    }

    // Parse one LF-terminated report with a canonical unsigned decimal.
    // Keep both observations independent of the expected values.
    fn payload_report(report: &str) -> Option<Observation<'_>> {
        let line = report.strip_suffix('\n')?.strip_prefix("payloads\t")?;
        let (number, digest) = line.split_once('\t')?;
        let count = number.parse::<usize>().ok()?;
        if count.to_string() != number || digest.contains(['\n', '\t']) {
            return None;
        }
        Some(Observation {
            count,
            total: digest.as_bytes(),
        })
    }

    fn names<'a>(line: &'a str, kind: &str) -> Result<Vec<&'a str>, Failure> {
        let invalid = || (1, format!("Invalid {kind} resource names"));
        let mut fields = line.strip_suffix('\n').ok_or_else(invalid)?.split('\t');
        if fields.next() != Some(kind) {
            return Err(invalid());
        }
        let mut result = Vec::new();
        for name in fields {
            if !name.len().is_multiple_of(2)
                || !name
                    .bytes()
                    .all(|b| b.is_ascii_digit() || (b'A'..=b'F').contains(&b))
            {
                return Err(invalid());
            }
            result.push(name);
        }
        Ok(result)
    }

    // The paired CLR reader sends two LF-terminated lists of hex-encoded
    // UTF-8 paths before opening any payload. Never sort either list.
    fn exchange(
        input: &mut impl BufRead,
        reply: &mut impl Write,
    ) -> Result<Option<(usize, usize)>, Failure> {
        let mut required = String::new();
        let mut present = String::new();
        input.read_line(&mut required).map_err(io)?;
        let expected = names(&required, "required")?;
        unique_ids(&slots(expected.iter().copied()))
            .map_err(|_| (1, "Invalid required resource names".into()))?;
        input.read_line(&mut present).map_err(io)?;
        let actual = names(&present, "present")?;
        let physical = slots(actual.iter().copied());
        let ids: HashMap<_, _> = expected
            .iter()
            .enumerate()
            .map(|(i, &name)| (name, i))
            .collect();
        let archive: Vec<_> = actual
            .iter()
            .map(|name| ids.get(name).copied().unwrap_or(ids.len()))
            .collect();
        let decision = member_decision(ids.len(), &physical, &archive)
            .map_err(|_| (1, "Invalid present resource names".into()))?;
        match decision {
            Membership::Complete => writeln!(reply, "ok"),
            Membership::Missing(i) => writeln!(reply, "missing {i}"),
            Membership::Extra(i) => writeln!(reply, "extra {i}"),
        }
        .map_err(io)?;
        Ok(matches!(decision, Membership::Complete).then_some((expected.len(), actual.len())))
    }

    // Reply before the reader opens another entry. Reading ahead could turn
    // the first checksum error into a later decompression failure.
    fn verify_entries(
        input: &mut impl BufRead,
        reply: &mut impl Write,
        count: usize,
    ) -> Result<usize, Failure> {
        let invalid = || (1, "Invalid fetch digest frame".to_owned());
        let mut frame = String::new();
        let mut next = 0;
        while next < count {
            frame.clear();
            // Two SHA-256 values, a decimal index, separators and LF.
            input.take(160).read_line(&mut frame).map_err(io)?;
            let fields = frame
                .strip_prefix("digest\t")
                .and_then(|s| s.strip_suffix('\n'))
                .ok_or_else(invalid)?;
            let (index, pair) = fields.split_once('\t').ok_or_else(invalid)?;
            let slot = index.parse::<usize>().map_err(|_| invalid())?;
            if slot.to_string() != index {
                return Err(invalid());
            }
            let (declared, observed) = pair.split_once('\t').ok_or_else(invalid)?;
            match entry_pair(next, slot, declared.as_bytes(), observed.as_bytes()) {
                DigestPair::Invalid => return Err(invalid()),
                DigestPair::Mismatch => {
                    writeln!(reply, "mismatch {next}").map_err(io)?;
                    return Err((1, "Pack reader ignored a rejected digest".into()));
                }
                DigestPair::Match => writeln!(reply, "ok {next}").map_err(io)?,
            }
            next += 1;
        }
        Ok(next)
    }

    // The paired reader computes SHA-256 over the canonical entry array.
    // Reject a different total before it can report a missing ZIP member.
    fn verify_total(input: &mut impl BufRead, reply: &mut impl Write) -> Result<String, Failure> {
        let invalid = || (1, "Invalid fetch total frame".to_owned());
        let mut frame = String::new();
        // "total", two tabs, two hex SHA-256 values and LF.
        input.take(136).read_line(&mut frame).map_err(io)?;
        let (declared, observed) = frame
            .strip_prefix("total\t")
            .and_then(|s| s.strip_suffix('\n'))
            .and_then(|s| s.split_once('\t'))
            .ok_or_else(invalid)?;
        match digest_pair(declared.as_bytes(), observed.as_bytes()) {
            DigestPair::Invalid => return Err(invalid()),
            DigestPair::Mismatch => {
                writeln!(reply, "mismatch total").map_err(io)?;
                return Err((1, "Pack reader ignored a rejected total".into()));
            }
            DigestPair::Match => writeln!(reply, "ok total").map_err(io)?,
        }
        Ok(observed.to_owned())
    }

    fn verify_reader(
        input: &mut impl BufRead,
        mut reply: impl Write,
        structure: &Observation,
    ) -> Result<(usize, String), Failure> {
        let accepted = verify_total(input, &mut reply).and_then(|total| {
            let (count, present) = exchange(input, &mut reply)?
                .ok_or((2, "Pack reader ignored a rejected member list".into()))?;
            let digests = verify_entries(input, &mut reply, count)?;
            Ok((count, present, digests, total))
        });
        // Close the reply pipe and drain the reader on every path.
        drop(reply);
        let mut summary = Vec::new();
        input.read_to_end(&mut summary).map_err(io)?;
        let (count, present, digests, total) = accepted?;
        let summary = std::str::from_utf8(&summary).map_err(|e| (1, e.to_string()))?;
        let report = payload_report(summary);
        let reader = Observation {
            count,
            total: total.as_bytes(),
        };
        match reconcile(structure, &reader, present, digests, report.as_ref()) {
            Agreement::BadSummary => Err((1, "Missing verified manifest digest".into())),
            Agreement::InconsistentStructure => {
                Err((1, "Inconsistent fetch manifest observations".into()))
            }
            Agreement::Accepted => Ok((count, total)),
        }
    }

    fn verify_pack(
        input: &mut impl BufRead,
        mut reply: impl Write,
    ) -> Result<(usize, String), Failure> {
        let (rows, declared) = super::structure::wire::verify(input, &mut reply)?;
        verify_reader(
            input,
            reply,
            &Observation {
                count: rows,
                total: declared.as_bytes(),
            },
        )
    }

    fn verify(dll: &str, requested: &str, path: &Path) -> Result<String, Failure> {
        let mut child = Command::new("dotnet")
            .args([dll, "resources", "--fetch-reader", "--pack"])
            .arg(path)
            .arg("--structure")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()
            .map_err(io)?;
        let mut stdout = BufReader::new(child.stdout.take().expect("piped stdout"));
        let stdin = child.stdin.take().expect("piped stdin");
        // Drain stderr while exchanging names and digests, including long diagnostics
        // before the first frame. Close stdin on every path and reap the reader.
        let (output, response) = std::thread::scope(|scope| {
            let exchange_thread = scope.spawn(move || verify_pack(&mut stdout, stdin));
            (child.wait_with_output(), exchange_thread.join())
        });
        let output = output.map_err(io)?;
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
        let (count, actual) =
            response.map_err(|_| (1, "Pack reader exchange failed".to_owned()))??;
        if !same_digest(requested.as_bytes(), actual.as_bytes()) {
            return Err((
                1,
                format!("DigestMismatch: expected={requested} actual={actual}"),
            ));
        }
        Ok(format!(
            "resources verify: entries={count} totalSha256={actual}\n"
        ))
    }

    fn release_name(value: &str) -> bool {
        !value.is_empty()
            && value != "."
            && value != ".."
            && value
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-' | b'_'))
    }

    fn checked_report<'a>(installed: bool, digest: &str, record: &'a str) -> Result<&'a str, u8> {
        let observed = record
            .strip_prefix("resources verify: entries=")
            .and_then(|line| line.strip_suffix('\n'))
            .and_then(|line| line.split_once(" totalSha256="))
            .filter(|(count, _)| {
                count
                    .parse::<usize>()
                    .is_ok_and(|n| n.to_string() == *count)
            })
            .map_or("", |(_, sha)| sha);
        let rejection = record
            .parse::<u8>()
            .ok()
            .filter(|n| n.to_string() == record)
            .unwrap_or(0);
        match fetch_status(installed, digest.as_bytes(), observed.as_bytes(), rejection) {
            0 => Ok(record),
            error => Err(error),
        }
    }

    unsafe extern "C" {
        fn fcntl(fd: i32, cmd: i32, ...) -> i32;
    }

    // The transport captures verifier stdout and stderr. Inherit a separate
    // write end in this child tree only. The parent's copy stays CLOEXEC.
    fn report_path(writer: &std::io::PipeWriter) -> String {
        format!("/dev/fd/{}", writer.as_raw_fd())
    }

    fn download(mut command: Command, writer: &std::io::PipeWriter) -> std::io::Result<bool> {
        const F_SETFD: i32 = 2; // Linux and macOS
        let fd = writer.as_raw_fd();
        command.arg(report_path(writer)).stdout(Stdio::null());
        // SAFETY: the writer stays live through spawn. Only the forked child
        // clears close-on-exec, using async-signal-safe fcntl without allocation.
        unsafe {
            command.pre_exec(move || {
                if fcntl(fd, F_SETFD, 0) == -1 {
                    return Err(std::io::Error::last_os_error());
                }
                Ok(())
            });
        }
        Ok(command.status()?.success())
    }

    fn collect_report(
        run: impl FnOnce(&std::io::PipeWriter) -> std::io::Result<bool>,
    ) -> std::io::Result<(bool, String)> {
        let (reader, writer) = std::io::pipe()?;
        let installed = run(&writer)?;
        drop(writer);
        // The pinned transport waits for one verifier. Its canonical summary
        // or u8 fits in 128 bytes, below PIPE_BUF. Require EOF after the reply.
        // A descendant left behind on interruption must not stall the parent.
        const F_SETFL: i32 = 4;
        #[cfg(target_os = "linux")]
        const O_NONBLOCK: i32 = 0o4000;
        #[cfg(target_os = "macos")]
        const O_NONBLOCK: i32 = 4;
        // SAFETY: this is the live, privately owned read end of the pipe.
        if unsafe { fcntl(reader.as_raw_fd(), F_SETFL, O_NONBLOCK) } == -1 {
            return Err(std::io::Error::last_os_error());
        }
        let mut record = String::new();
        const MAX_REPORT: u64 = 128;
        reader.take(MAX_REPORT + 1).read_to_string(&mut record)?;
        if record.len() as u64 > MAX_REPORT {
            return Err(std::io::Error::other("Oversized verifier response"));
        }
        Ok((installed, record))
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
            let mut command = Command::new("chrono-distribution");
            command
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
                .args(["verify", dll, digest]);
            let (installed, record) =
                collect_report(|writer| download(command, writer)).map_err(io)?;
            let report = checked_report(installed, digest, &record)
                .map_err(|code| (code, format!("FetchFailed: {prefix}-{digest}")))?;
            print!("{report}");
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
            [mode, dll] if mode == "filemap-actors" => filemap_actors(dll),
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
                format!("Usage: {COMMAND} HEX64 [--prefix NAME] [--out DIRECTORY]"),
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
        use crate::membership;

        fn observation(count: usize, total: &str) -> Observation<'_> {
            Observation {
                count,
                total: total.as_bytes(),
            }
        }

        #[test]
        fn each_count_and_total_is_independently_required() {
            use Agreement::*;
            let a = "a".repeat(64);
            let b = "b".repeat(64);
            let good = observation(1, &a);
            assert_eq!(reconcile(&good, &good, 1, 1, Some(&good)), Accepted);
            assert_eq!(reconcile(&good, &good, 0, 1, Some(&good)), BadSummary);
            assert_eq!(reconcile(&good, &good, 1, 0, Some(&good)), BadSummary);
            for other in [
                observation(0, &a),
                observation(1, &b),
                observation(usize::MAX, &a),
            ] {
                assert_eq!(reconcile(&other, &good, 1, 1, None), BadSummary);
                assert_eq!(
                    reconcile(&other, &good, 1, 1, Some(&good)),
                    InconsistentStructure
                );
                assert_eq!(reconcile(&good, &good, 1, 1, Some(&other)), BadSummary);
                let n = other.count;
                assert_eq!(reconcile(&good, &other, n, n, Some(&good)), BadSummary);
            }
            let upper = a.to_uppercase();
            let bad = observation(1, &upper);
            assert_eq!(reconcile(&bad, &bad, 1, 1, Some(&bad)), BadSummary);
        }

        #[test]
        fn structural_observations_must_agree_with_the_later_payload_report() {
            let hex = |s: &str| s.bytes().map(|b| format!("{b:02X}")).collect::<String>();
            let a = "a".repeat(64);
            let b = "b".repeat(64);
            let prefix = format!(
                "archive\t{}\nroot\t{}\t{}\t{}\t{}\t{}\nschema\t{}\nversion\t3\nrows\t0\nsyntax\t{}\n",
                hex("manifest.json"), hex("entries"), hex("version"), hex("schema"),
                hex("totalSha256"), hex("entryCount"), hex("trureturing.scribe.resource-pack"), hex(&a)
            );
            let empty = "required\npresent\n";
            let one = format!("required\t41\npresent\t41\ndigest\t0\t{a}\t{a}\n");
            for (count, total, members, accepted) in [
                (0, &a, empty, true),
                (0, &b, empty, false),
                (1, &a, one.as_str(), false),
            ] {
                let input = format!(
                    "{prefix}total\t{total}\t{total}\n{members}payloads\t{count}\t{total}\n"
                );
                let result = verify_pack(&mut input.as_bytes(), Vec::new());
                let expected = if accepted {
                    Ok((count, total.clone()))
                } else {
                    Err((1, "Inconsistent fetch manifest observations".into()))
                };
                assert_eq!(result, expected);
            }
        }

        #[test]
        fn reader_rejects_the_summary_before_reconciling_structure_and_drains_on_error() {
            let hex = |s: &str| s.bytes().map(|b| format!("{b:02X}")).collect::<String>();
            let a = "a".repeat(64);
            let b = "b".repeat(64);
            let prefix = format!(
                "archive\t{}\nroot\t{}\t{}\t{}\t{}\t{}\nschema\t{}\nversion\t3\nrows\t0\nsyntax\t{}\ntotal\t{b}\t{b}\nrequired\t41\npresent\t41\ndigest\t0\t{a}\t{a}\n",
                hex("manifest.json"), hex("version"), hex("schema"), hex("entryCount"),
                hex("entries"), hex("totalSha256"), hex("trureturing.scribe.resource-pack"), hex(&a)
            );
            for summary in [
                String::new(),
                format!("payloads\t0\t{b}\n"),
                format!("payloads\t01\t{b}\n"),
                format!("payloads\t+1\t{b}\n"),
                format!("payloads\t1\t{a}\n"),
                format!("payloads\t1\t{b}"),
                format!("payloads\t1\t{b}\nextra\n"),
                format!("payloads\t1\t{b}\n").repeat(2),
                format!("payloads\t1\t{b}\n"),
            ] {
                let data = format!("{prefix}{summary}");
                let mut input = data.as_bytes();
                let mut reply = Vec::new();
                let expected = if summary == format!("payloads\t1\t{b}\n") {
                    "Inconsistent fetch manifest observations"
                } else {
                    "Missing verified manifest digest"
                };
                assert_eq!(
                    verify_pack(&mut input, &mut reply),
                    Err((1, expected.into()))
                );
                assert!(input.is_empty());
                assert_eq!(reply, b"ok archive\nok root\nok schema\nok version\nok rows\nok syntax\nok total\nok\nok 0\n");
            }
            let data = prefix.replace(&format!("total\t{b}\t{b}"), &format!("total\t{b}\t{a}"));
            let mut input = data.as_bytes();
            let mut reply = Vec::new();
            assert_eq!(
                verify_pack(&mut input, &mut reply),
                Err((1, "Pack reader ignored a rejected total".into()))
            );
            assert!(input.is_empty());
            assert!(reply.ends_with(b"ok syntax\nmismatch total\n"));
        }

        #[test]
        fn total_rejection_precedes_membership_and_cannot_be_overridden_by_a_summary() {
            let a = "a".repeat(64);
            let b = "b".repeat(64);
            let frames = format!("total\t{a}\t{b}\nrequired\t41\npresent\npayloads\t1\t{a}\n");
            let mut reply = Vec::new();
            assert!(
                verify_reader(&mut frames.as_bytes(), &mut reply, &observation(1, &a)).is_err()
            );
            assert_eq!(reply, b"mismatch total\n");
        }

        #[test]
        fn only_a_complete_total_pair_can_authorize_membership() {
            let a = "a".repeat(64);
            for frame in [
                String::new(),
                format!("total\t{a}\t{a}"),
                format!("total\t{a}\t{a}\r\n"),
                format!("total\t{a}\t{a}\textra\n"),
                format!("total\t{a}\t{a}{a}\n"),
                format!("total\t{a}\t{}\n", a.to_uppercase()),
                format!("total\t{}\t{a}\n", &a[..63]),
                format!("digest\t0\t{a}\t{a}\n"),
                "required\npresent\n".to_owned(),
            ] {
                let mut reply = Vec::new();
                assert!(verify_total(&mut frame.as_bytes(), &mut reply).is_err());
                assert!(reply.is_empty());
            }
            let valid = format!("total\t{a}\t{a}\n");
            assert!(verify_total(&mut valid.as_bytes(), &mut &mut [][..]).is_err());
            let mut reply = Vec::new();
            assert!(verify_reader(
                &mut valid.repeat(2).as_bytes(),
                &mut reply,
                &observation(1, &a)
            )
            .is_err());
            assert_eq!(reply, b"ok total\n");
        }

        #[test]
        fn final_payload_report_must_repeat_the_verified_total() {
            let a = "a".repeat(64);
            let b = "b".repeat(64);
            let frames = format!(
                "total\t{a}\t{a}\nrequired\t41\npresent\t41\ndigest\t0\t{b}\t{b}\npayloads\t1\t"
            );
            for total in [&a, &b] {
                let mut reply = Vec::new();
                let report = format!("{frames}{total}\n");
                let result = verify_reader(&mut report.as_bytes(), &mut reply, &observation(1, &a));
                assert_eq!(reply, b"ok total\nok\nok 0\n");
                if total == &a {
                    assert_eq!(result, Ok((1, a.clone())));
                } else {
                    assert!(result.is_err());
                }
            }
        }

        #[test]
        fn entry_digest_rejection_stops_before_reading_the_next_payload() {
            let a = "a".repeat(64);
            let b = "b".repeat(64);
            for bad in 0..=3 {
                let mut frames = String::new();
                for i in 0..3 {
                    let digest = if i == bad { &b } else { &a };
                    frames.push_str(&format!("digest\t{i}\t{a}\t{digest}\n"));
                }
                let mut input = frames.as_bytes();
                let mut reply = Vec::new();
                let result = verify_entries(&mut input, &mut reply, 3);
                let mut expected: String = (0..bad).map(|i| format!("ok {i}\n")).collect();
                if bad == 3 {
                    assert_eq!(result, Ok(3));
                    assert!(input.is_empty());
                } else {
                    assert_eq!(result.unwrap_err().0, 1);
                    expected.push_str(&format!("mismatch {bad}\n"));
                    assert_eq!(input.iter().filter(|&&b| b == b'\n').count(), 2 - bad);
                }
                assert_eq!(reply, expected.as_bytes());
            }
        }

        #[test]
        fn an_entry_requires_a_complete_ordered_digest_pair_and_a_live_writer() {
            let a = "a".repeat(64);
            for frame in [
                String::new(),
                format!("digest\t1\t{a}\t{a}\n"),
                format!("digest\t00\t{a}\t{a}\n"),
                format!("digest\t0\t{a}\t{a}"),
                format!("digest\t0\t{a}\t{a}\textra\n"),
                format!("digest\t0\t{a}\t{}\n", a.to_uppercase()),
                format!("digest\t0\t{a}\t{a}{a}\n"),
                format!("payloads\t1\t{a}\n"),
            ] {
                let mut reply = Vec::new();
                assert!(verify_entries(&mut frame.as_bytes(), &mut reply, 1).is_err());
                assert!(reply.is_empty());
            }
            let frame = format!("digest\t0\t{a}\t{a}\n");
            let mut reply = Vec::new();
            assert!(verify_entries(&mut frame.repeat(2).as_bytes(), &mut reply, 2).is_err());
            assert_eq!(reply, b"ok 0\n");
            assert!(verify_entries(&mut frame.as_bytes(), &mut &mut [][..], 1).is_err());
            assert_eq!(verify_entries(&mut &[][..], &mut &mut [][..], 0), Ok(0));
        }

        #[test]
        fn overlapping_fetches_only_return_their_own_reports() {
            let digest = "a".repeat(64);
            let other = "b".repeat(64);
            let first = format!("resources verify: entries=0 totalSha256={digest}\n");
            let second = format!("resources verify: entries=1 totalSha256={other}\n");
            for (a, b) in [(&*first, "2"), ("2", &*second), (&*first, &*second)] {
                // Both cold fetches start. B finishes between A's callback and
                // A's transport return, the ordering that lost A's old status.
                let (ok_a, report_a) = collect_report(|writer_a| {
                    let (ok_b, report_b) = collect_report(|writer_b| {
                        fs::write(report_path(writer_a), a)?;
                        fs::write(report_path(writer_b), b)?;
                        Ok(b == second)
                    })?;
                    assert_eq!(
                        checked_report(ok_b, &other, &report_b),
                        if ok_b { Ok(b) } else { Err(2) }
                    );
                    Ok(a == first)
                })
                .unwrap();
                assert_eq!(
                    checked_report(ok_a, &digest, &report_a),
                    if ok_a { Ok(a) } else { Err(2) }
                );
            }
        }

        #[test]
        fn interrupted_writer_cannot_block_or_supply_a_later_fetch() {
            let mut orphan = None;
            let result = collect_report(|mut writer| {
                orphan = Some(writer.try_clone()?);
                writer.write_all(b"2")?;
                Ok(false)
            });
            assert_eq!(result.unwrap_err().kind(), std::io::ErrorKind::WouldBlock);
            let mut orphan = orphan.unwrap();
            assert_eq!(
                orphan.write(b"2").unwrap_err().kind(),
                std::io::ErrorKind::BrokenPipe
            );
            let (_, missing) = collect_report(|_| Ok(false)).unwrap();
            assert_eq!(checked_report(false, "", &missing), Err(1));
            let digest = "a".repeat(64);
            let summary = format!("resources verify: entries=0 totalSha256={digest}\n");
            let (installed, retry) = collect_report(|mut writer| {
                writer.write_all(summary.as_bytes())?;
                Ok(true)
            })
            .unwrap();
            assert_eq!(
                checked_report(installed, &digest, &retry),
                Ok(summary.as_str())
            );
        }

        #[test]
        fn malformed_or_oversized_pipe_payloads_are_not_reports() {
            for payload in [vec![0xff], vec![b'0'; 129]] {
                assert!(collect_report(|writer| {
                    fs::write(report_path(writer), &payload)?;
                    Ok(true)
                })
                .is_err());
            }
        }

        #[test]
        fn a_success_requires_one_complete_matching_verifier_reply() {
            let digest = "a".repeat(64);
            let summary = format!(
                "resources verify: entries={} totalSha256={digest}\n",
                usize::MAX
            );
            assert_eq!(
                checked_report(true, &digest, &summary),
                Ok(summary.as_str())
            );
            assert_eq!(checked_report(false, &digest, &summary), Err(1));
            assert_eq!(checked_report(true, &"b".repeat(64), &summary), Err(1));
            for record in [
                "",
                "0",
                "2",
                "1",
                summary.trim_end(),
                &format!("{summary}{summary}"),
                &format!("{summary}\0"),
                &summary.replace("entries=", "entries=0"),
            ] {
                assert_eq!(checked_report(true, &digest, record), Err(1));
            }
            for code in 1..=u8::MAX {
                assert_eq!(checked_report(false, &digest, &code.to_string()), Err(code));
            }
            for record in ["", "0", "+2", "02", "256", "2\n"] {
                assert_eq!(checked_report(false, &digest, record), Err(1));
            }
        }

        #[test]
        fn membership_agrees_with_ordered_set_difference() {
            // Include all orders, empty inputs and simultaneous omissions and additions.
            for count in 0..=4 {
                for len in 0..=4 {
                    for mut code in 0..5usize.pow(len) {
                        let archive: Vec<_> = (0..len)
                            .map(|_| {
                                let id = code % 5;
                                code /= 5;
                                id
                            })
                            .collect();
                        let missing = (0..count).find(|id| !archive.contains(id));
                        let extra = archive.iter().position(|&id| id >= count);
                        match membership(count, &archive) {
                            Membership::Complete => assert_eq!((missing, extra), (None, None)),
                            Membership::Missing(i) => assert_eq!(missing, Some(i)),
                            Membership::Extra(i) => assert_eq!((missing, extra), (None, Some(i))),
                        }
                    }
                }
            }
        }

        #[test]
        fn membership_preserves_manifest_then_archive_order() {
            for (request, response) in [
                ("required\npresent\n", "ok\n"),
                ("required\t41\t42\npresent\t42\t41\n", "ok\n"),
                ("required\t41\t42\npresent\t42\t43\n", "missing 0\n"),
                ("required\t41\t42\t43\npresent\t41\n", "missing 1\n"),
                ("required\t41\npresent\t41\t5A\t42\n", "extra 1\n"),
                ("required\npresent\t\n", "extra 0\n"),
                ("required\t41\npresent\t61\n", "missing 0\n"),
            ] {
                let mut reply = Vec::new();
                let decision = exchange(&mut request.as_bytes(), &mut reply).unwrap();
                assert_eq!(reply, response.as_bytes(), "{request}");
                assert_eq!(decision.is_some(), response == "ok\n", "{request}");
            }
        }

        #[test]
        fn duplicate_members_precede_set_difference_without_reading_the_next_frame() {
            for (request, kind, remaining) in [
                (
                    "required\t41\t41\npresent\t42\n",
                    "required",
                    "present\t42\n",
                ),
                ("required\t41\npresent\t42\t42\nnext\n", "present", "next\n"),
                ("required\t41\npresent\t41\t41\nnext\n", "present", "next\n"),
            ] {
                let mut input = request.as_bytes();
                let mut reply = Vec::new();
                assert_eq!(
                    exchange(&mut input, &mut reply),
                    Err((1, format!("Invalid {kind} resource names")))
                );
                assert_eq!(input, remaining.as_bytes());
                assert!(reply.is_empty());
            }
        }

        #[test]
        fn failed_reply_never_authorizes_the_reader() {
            let mut closed = &mut [][..];
            let result = exchange(&mut b"required\npresent\n".as_slice(), &mut closed);
            assert_eq!(result.unwrap_err().0, 1);
        }

        #[test]
        fn incomplete_or_invalid_member_frames_never_authorize_a_pack() {
            for request in [
                "",
                "required\n",
                "required\npresent",
                "required\t0\npresent\n",
                "required\npresent\tZZ\n",
                "required\t41\t41\npresent\t41\n",
                "required\t41\npresent\t41\t41\n",
                "present\nrequired\n",
                "resources verify: entries=0 totalSha256=abc\n",
            ] {
                let mut reply = Vec::new();
                assert!(
                    exchange(&mut request.as_bytes(), &mut reply).is_err(),
                    "{request}"
                );
                assert!(reply.is_empty());
            }
        }

        #[test]
        fn filemap_actors_reports_the_reader_identity_from_stdout() {
            for report in [
                b"Example.PackVerifier\n".as_slice(),
                b"Example.PackVerifier\r\n",
            ] {
                assert_eq!(
                    filemap_actors_json(Some(0), report, b"").unwrap(),
                    r#"{"producer":"trureturing-scribe-fetch","packVerifier":"Example.PackVerifier"}"#
                );
            }
        }

        #[test]
        fn filemap_actors_distinguishes_failed_unsupported_and_malformed_readers() {
            let legacy_usage = b"usage: resources pack --out <file> | resources verify --pack <file> | resources release --out <directory>\n";
            assert_eq!(
                filemap_actors_json(Some(2), b"", legacy_usage)
                    .unwrap_err()
                    .0,
                3
            );
            assert_eq!(
                filemap_actors_json(Some(2), b"", b"runtime error")
                    .unwrap_err()
                    .0,
                1
            );
            assert_eq!(filemap_actors_json(None, b"", b"").unwrap_err().0, 1);
            for report in [
                b"".as_slice(),
                b"Name\n",
                b"Example..Name\n",
                b"Example.Name\"\n",
                b"Example.Name\nsecond line\n",
                b"Example.Name",
                b"Example.\xff\n",
            ] {
                assert_eq!(filemap_actors_json(Some(0), report, b"").unwrap_err().0, 4);
            }
        }

        #[test]
        fn only_the_canonical_verified_summary_binds_the_requested_digest() {
            let digest = "ab".repeat(32);
            let report = format!("payloads\t0\t{digest}\n");
            let observed = payload_report(&report).unwrap();
            assert_eq!(observed.count, 0);
            assert_eq!(observed.total, digest.as_bytes());
            assert!(payload_report(report.trim_end()).is_none());
            assert!(same_digest(digest.as_bytes(), digest.as_bytes()));
            assert!(!same_digest(digest.as_bytes(), "ba".repeat(32).as_bytes()));
            assert!(!same_digest(
                digest.to_uppercase().as_bytes(),
                digest.to_uppercase().as_bytes()
            ));
            assert!(payload_report(&format!("{report}{report}")).is_none());
            assert!(payload_report(&format!(
                "resources verify: entries=0 totalSha256={digest}\n"
            ),)
            .is_none());
            assert!(
                payload_report(&format!("resources pack: entries=0 totalSha256={digest}"),)
                    .is_none()
            );
        }
    }
}

#[cfg(not(verus_keep_ghost))]
fn main() -> std::process::ExitCode {
    native::run()
}
