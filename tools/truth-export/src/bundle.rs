use crate::{bundle_policy, canonical, Result};
use serde::{Deserialize, Serialize};
use serde_json::{json, Map};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, HashSet};
use std::fs::{self, File};
use std::io::{BufRead, BufReader, Read, Write};
use std::path::Path;

const REPOSITORY: &str = "the-omega-institute/trureturing";
const PRODUCER: &str = "the-omega-institute/trureturing-harness-truth";
const INPUTS: [(&str, &str); 5] = [
    ("source_snapshot", "source-snapshot.v1.json"),
    ("truth_graph", "truth-graph.v1.json"),
    ("truth_export", "truth-export.v1.json"),
    ("blueprint_index", "blueprint-index.v1.json"),
    ("raw_lean_report", "raw-lean-report.json"),
];

// A single JSON line precedes the five binary payloads in INPUTS order.
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    source_commit: String,
    source_tree: String,
    producer_commit: String,
    protected: bool,
    checks: Vec<Check>,
    produced_at: String,
    lengths: [u64; 5],
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Check {
    name: String,
    conclusion: String,
}

#[derive(Deserialize)]
struct Snapshot {
    schema: String,
    source_repo: String,
    source_commit: String,
    source_tree: String,
    producer_package_commit: String,
    truth_graph_sha256: String,
    raw_lean_report_sha256: String,
    declarations_sha256: String,
}

fn validate(request: &Request) -> Result<()> {
    if !crate::oid(&request.source_commit)
        || !crate::oid(&request.source_tree)
        || !crate::oid(&request.producer_commit)
        || request.source_commit.len() != request.source_tree.len()
    {
        return Err("invalid source or producer identity".into());
    }
    let mut names = HashSet::new();
    for check in &request.checks {
        if check.name.trim().is_empty()
            || check.conclusion != "success"
            || !names.insert(&check.name)
        {
            return Err("invalid or duplicate required check".into());
        }
    }
    if request.lengths.contains(&0) {
        return Err("empty release artifact".into());
    }
    Ok(())
}

fn copy_artifact(input: &mut impl Read, output: &mut impl Write, length: u64) -> Result<String> {
    let mut source = input.take(length);
    let mut hash = Sha256::new();
    let mut buffer = [0u8; 65536];
    loop {
        let count = source.read(&mut buffer)?;
        if count == 0 {
            break;
        }
        output.write_all(&buffer[..count])?;
        hash.update(&buffer[..count]);
    }
    if source.limit() != 0 {
        return Err("truncated release artifact".into());
    }
    Ok(format!("{:x}", hash.finalize()))
}

fn create(dir: &Path, name: &str, data: &[u8]) -> Result<()> {
    File::create_new(dir.join(name))?.write_all(data)?;
    Ok(())
}

pub fn write(dir: &Path, mut input: impl BufRead) -> Result<()> {
    let mut header = String::new();
    input.read_line(&mut header)?;
    let request: Request = serde_json::from_str(&header)?;
    validate(&request)?;
    fs::create_dir_all(dir)?;
    if fs::read_dir(dir)?.next().is_some() {
        return Err("expected an empty Truth output directory".into());
    }
    let mut hashes = BTreeMap::new();
    let mut artifacts = Map::new();
    for ((key, name), length) in INPUTS.into_iter().zip(request.lengths) {
        let mut file = File::create_new(dir.join(name))?;
        let hash = copy_artifact(&mut input, &mut file, length)?;
        artifacts.insert(
            key.to_owned(),
            json!({"file":name, "sha256":format!("sha256:{hash}")}),
        );
        hashes.insert(name, hash);
    }
    if !input.fill_buf()?.is_empty() {
        return Err("unexpected bytes after raw Lean report".into());
    }
    let snapshot: Snapshot = serde_json::from_reader(BufReader::new(File::open(
        dir.join("source-snapshot.v1.json"),
    )?))?;
    if snapshot.schema != "source-snapshot"
        || snapshot.source_repo != REPOSITORY
        || !bundle_policy::matches_source(
            snapshot.source_commit.as_bytes(),
            snapshot.source_tree.as_bytes(),
            snapshot.producer_package_commit.as_bytes(),
            request.source_commit.as_bytes(),
            request.source_tree.as_bytes(),
            request.producer_commit.as_bytes(),
        )
    {
        return Err("snapshot and bundle source differ".into());
    }
    if !bundle_policy::matches_artifacts(
        format!("sha256:{}", hashes["raw-lean-report.json"]).as_bytes(),
        format!("sha256:{}", hashes["truth-graph.v1.json"]).as_bytes(),
        format!("sha256:{}", hashes["truth-export.v1.json"]).as_bytes(),
        snapshot.raw_lean_report_sha256.as_bytes(),
        snapshot.truth_graph_sha256.as_bytes(),
        snapshot.declarations_sha256.as_bytes(),
    ) {
        return Err("report, graph or export changed after validation".into());
    }
    let sums: String = hashes
        .iter()
        .map(|(name, hash)| format!("{hash}  {name}\n"))
        .collect();
    let digest = format!("sha256:{:x}", Sha256::digest(sums.as_bytes()));
    let manifest = json!({
        "schema":"truth-release-scheduled",
        "source":{"source_repo":REPOSITORY, "source_commit":request.source_commit,
                  "source_tree":request.source_tree},
        "trust":{"commit_on_protected_dev":request.protected, "required_checks":request.checks},
        "producer":{"package_repo":PRODUCER, "package_commit":request.producer_commit,
                    "read_only":true},
        "artifacts": artifacts,
        "sha256sums_digest":digest,
        "produced_at":request.produced_at,
    });
    let publication = json!({
        "schema":"truth-release-publication.v1", "release_digest":digest, "bundle_ref":digest,
        "source_commit":request.source_commit, "source_tree":request.source_tree,
        "producer_commit":request.producer_commit,
    });
    create(dir, "SHA256SUMS", sums.as_bytes())?;
    create(
        dir,
        "release-manifest.v1.json",
        &canonical::bytes(&manifest),
    )?;
    create(
        dir,
        "truth-release-publication.v1.json",
        &canonical::bytes(&publication),
    )?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::Value;
    use std::io;

    fn input() -> (Value, Vec<u8>) {
        let hash = |data| format!("sha256:{:x}", Sha256::digest(data));
        let snapshot = canonical::bytes(&json!({
            "schema":"source-snapshot","source_repo":REPOSITORY,
            "source_commit":"a".repeat(40),"source_tree":"b".repeat(40),
            "producer_package_commit":"c".repeat(40),
            "declarations_sha256":hash(b"e"),
            "truth_graph_sha256":hash(b"g"), "raw_lean_report_sha256":hash(b"r"),
        }));
        let header = json!({
            "source_commit":"a".repeat(40),"source_tree":"b".repeat(40),
            "producer_commit":"c".repeat(40),"protected":true,"produced_at":"2026-01-01",
            "checks":[],"lengths":[snapshot.len(),1,1,1,1],
        });
        (header, [snapshot.as_slice(), b"geir"].concat())
    }

    fn attempt(header: Value, data: &[u8], expected: bool) {
        let line = canonical::bytes(&header);
        let dir = std::env::temp_dir().join(format!(
            "truth-bundle-test-{}-{:?}",
            std::process::id(),
            std::thread::current().id()
        ));
        fs::create_dir(&dir).unwrap();
        let result = write(&dir, line.as_slice().chain(data));
        let publication = dir.join("truth-release-publication.v1.json");
        assert_eq!(result.is_ok(), expected, "{result:?}");
        assert_eq!(publication.exists(), expected);
        if expected {
            assert_eq!(fs::read_dir(&dir).unwrap().count(), 8);
            let manifest: Value =
                crate::read(dir.join("release-manifest.v1.json").to_str().unwrap()).unwrap();
            assert_eq!(
                manifest["producer"]["package_repo"],
                "the-omega-institute/trureturing-harness-truth"
            );
            assert_eq!(
                manifest["producer"]["package_commit"],
                header["producer_commit"]
            );
            let mut rows = Vec::new();
            for (_, file) in INPUTS {
                let bytes = fs::read(dir.join(file)).unwrap();
                rows.push((file, format!("{:x}  {file}\n", Sha256::digest(bytes))));
            }
            rows.sort();
            let sums: String = rows.into_iter().map(|(_, s)| s).collect();
            assert_eq!(fs::read_to_string(dir.join("SHA256SUMS")).unwrap(), sums);
            let digest = format!("sha256:{:x}", Sha256::digest(sums));
            let reference: Value = crate::read(publication.to_str().unwrap()).unwrap();
            assert_eq!(reference["release_digest"], digest);
            assert_eq!(reference["bundle_ref"], digest);
            assert!(write(&dir, line.as_slice().chain(data)).is_err());
        }
        fs::remove_dir_all(dir).unwrap();
    }

    #[test]
    fn canonical_eight_file_bundle() {
        let (header, data) = input();
        attempt(header, &data, true);
    }

    #[test]
    fn invalid_bindings_never_publish() {
        let (header, data) = input();
        for key in ["source_commit", "source_tree", "producer_commit"] {
            let mut other = header.clone();
            other[key] = json!("d".repeat(40));
            attempt(other, &data, false);
        }
        let check = json!({"name":"gate","conclusion":"success"});
        for checks in [
            json!([check, check]),
            json!([{"name":"gate","conclusion":"failure"}]),
        ] {
            let mut other = header.clone();
            other["checks"] = checks;
            attempt(other, &data, false);
        }
        // The four trailing bytes in input() are graph, export, index and report.
        for offset in [1, 3, 4] {
            let mut broken = data.clone();
            broken[data.len() - offset] ^= 1;
            attempt(header.clone(), &broken, false);
        }
        attempt(header.clone(), &data[..data.len() - 1], false);
        attempt(header, &[data.as_slice(), b"!"].concat(), false);
    }

    #[test]
    fn missing_export_digest_prevents_issuance_and_restoring_it_allows_retry() {
        let (header, data) = input();
        let (snapshot, tail) = data.split_at(data.len() - 4);
        let mut value: Value = serde_json::from_slice(snapshot).unwrap();
        value.as_object_mut().unwrap().remove("declarations_sha256");
        let changed = canonical::bytes(&value);
        let mut missing = header.clone();
        missing["lengths"][0] = json!(changed.len());
        attempt(missing, &[changed.as_slice(), tail].concat(), false);
        attempt(header, &data, true);
    }

    #[test]
    fn streams_more_than_two_gibibytes() {
        let length = (1_u64 << 31) + 1;
        let mut data = io::repeat(0).take(length);
        let digest = copy_artifact(&mut data, &mut io::sink(), length).unwrap();
        assert_eq!(data.limit(), 0);
        assert_eq!(digest.len(), 64);
    }
}
