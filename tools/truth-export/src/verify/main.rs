//! Offline release verifier. All identities and digests are checked before success.
#[path = "../../../../verification/truth-binding.rs"]
mod binding;
#[path = "../canonical.rs"]
mod canonical;
#[allow(dead_code)]
#[path = "../../../../verification/resource-manifest.rs"]
mod manifest;
mod models;
mod report;

use serde::Deserialize;
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::{collections::HashSet, fs, path::Path};

type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;
fn require(ok: bool, reason: &str) -> Result<()> {
    if ok {
        Ok(())
    } else {
        Err(reason.to_owned().into())
    }
}
fn hex(text: &str) -> bool {
    text.bytes()
        .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
}
fn oid(text: &str) -> bool {
    matches!(text.len(), 40 | 64) && hex(text)
}
fn digest(text: &str) -> bool {
    text.strip_prefix("sha256:")
        .is_some_and(|x| x.len() == 64 && hex(x))
}
fn hash(data: &[u8]) -> String {
    format!("sha256:{:x}", Sha256::digest(data))
}
fn file(root: &Path, name: &str) -> Result<fs::File> {
    require(
        !name.is_empty() && !matches!(name, "." | "..") && !name.contains(['/', '\\']),
        "invalid bundle path",
    )?;
    let path = root.join(name);
    require(
        path.symlink_metadata()?.is_file(),
        "expected regular bundle file",
    )?;
    Ok(fs::File::open(path)?)
}
fn read(root: &Path, name: &str) -> Result<Vec<u8>> {
    Ok(std::io::read_to_string(file(root, name)?)?.into_bytes())
}

// A derived serde struct also accepts positional arrays. Demand JSON objects
// here, retaining duplicate-key rejection for noncanonical historical metadata.
struct Metadata(Value);
impl<'de> Deserialize<'de> for Metadata {
    fn deserialize<D: serde::Deserializer<'de>>(d: D) -> std::result::Result<Self, D::Error> {
        struct Fields;
        impl<'de> serde::de::Visitor<'de> for Fields {
            type Value = Metadata;
            fn expecting(&self, f: &mut std::fmt::Formatter) -> std::fmt::Result {
                f.write_str("Truth metadata")
            }
            fn visit_str<E>(self, s: &str) -> std::result::Result<Metadata, E> {
                Ok(Metadata(s.into()))
            }
            fn visit_bool<E>(self, b: bool) -> std::result::Result<Metadata, E> {
                Ok(Metadata(b.into()))
            }
            fn visit_map<M: serde::de::MapAccess<'de>>(
                self,
                mut m: M,
            ) -> std::result::Result<Metadata, M::Error> {
                let mut map = serde_json::Map::new();
                while let Some((key, Metadata(value))) = m.next_entry::<String, Metadata>()? {
                    if map.insert(key, value).is_some() {
                        return Err(serde::de::Error::custom("duplicate metadata field"));
                    }
                }
                Ok(Metadata(Value::Object(map)))
            }
            fn visit_seq<S: serde::de::SeqAccess<'de>>(
                self,
                mut s: S,
            ) -> std::result::Result<Metadata, S::Error> {
                let mut array = Vec::new();
                while let Some(Metadata(row)) = s.next_element()? {
                    array.push(row)
                }
                Ok(Metadata(Value::Array(array)))
            }
        }
        d.deserialize_any(Fields)
    }
}
fn metadata(root: &Path, name: &str) -> Result<Value> {
    Ok(serde_json::from_reader::<_, Metadata>(file(root, name)?)?.0)
}
fn shape(v: &Value, required: &str, optional: &str) -> Result<()> {
    let map = v.as_object().ok_or("expected object")?;
    for k in required.split_whitespace() {
        require(map.contains_key(k), &format!("missing {k}"))?
    }
    for k in map.keys() {
        require(
            required
                .split_whitespace()
                .chain(optional.split_whitespace())
                .any(|key| key == k),
            &format!("unexpected {k}"),
        )?
    }
    Ok(())
}
fn string<'a>(v: &'a Value, k: &str) -> Result<&'a str> {
    v[k].as_str()
        .ok_or_else(|| format!("expected string {k}").into())
}
fn array<'a>(v: &'a Value, k: &str) -> Result<&'a [Value]> {
    Ok(v[k]
        .as_array()
        .ok_or_else(|| format!("expected array {k}"))?)
}
fn revision(v: &Value, src: &Value) -> Result<()> {
    require(
        binding::revision(
            string(v, "source_commit")?.as_bytes(),
            string(v, "source_tree")?.as_bytes(),
            string(src, "source_commit")?.as_bytes(),
            string(src, "source_tree")?.as_bytes(),
        ),
        "mixed source revision",
    )
}
fn validate_metadata(root: &Path, m: &Value, expected: &str) -> Result<()> {
    shape(
        m,
        "schema source trust producer artifacts sha256sums_digest produced_at",
        "",
    )?;
    let schema = string(m, "schema")?;
    require(
        matches!(schema, "truth-release" | "truth-release-scheduled")
            && m["sha256sums_digest"] == expected,
        "release schema or digest",
    )?;
    string(m, "produced_at")?;
    let src = &m["source"];
    shape(src, "source_repo source_commit source_tree", "")?;
    string(src, "source_repo")?;
    let (commit, tree) = (string(src, "source_commit")?, string(src, "source_tree")?);
    require(
        oid(commit) && oid(tree) && commit.len() == tree.len(),
        "invalid source",
    )?;
    let producer = &m["producer"];
    shape(producer, "package_repo package_commit read_only", "")?;
    string(producer, "package_repo")?;
    require(
        oid(string(producer, "package_commit")?) && producer["read_only"] == true,
        "invalid producer",
    )?;
    let trust = &m["trust"];
    shape(
        trust,
        "commit_on_protected_dev required_checks",
        "blessed_by",
    )?;
    require(
        trust["commit_on_protected_dev"].is_boolean()
            && trust.get("blessed_by").is_none_or(Value::is_string),
        "invalid trust",
    )?;
    let mut names = HashSet::new();
    for row in array(trust, "required_checks")? {
        shape(row, "name conclusion", "")?;
        let name = string(row, "name")?;
        require(
            !name.trim().is_empty() && names.insert(name) && row["conclusion"] == "success",
            "invalid required check",
        )?;
    }
    require(
        schema == "truth-release-scheduled" || !names.is_empty(),
        "required checks missing",
    )?;
    let record = "truth-release-publication.v1.json";
    match fs::symlink_metadata(root.join(record)) {
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(()),
        other => {
            other?;
        }
    }
    let p = metadata(root, record)?;
    shape(
        &p,
        "schema source_commit source_tree producer_commit release_digest bundle_ref",
        "",
    )?;
    require(
        p["schema"] == "truth-release-publication.v1"
            && p["release_digest"] == expected
            && p["bundle_ref"] == expected
            && p["producer_commit"] == producer["package_commit"],
        "publication identity",
    )?;
    revision(&p, src)
}

fn entry(rank: usize, sha: &str) -> Result<manifest::Entry> {
    require(digest(sha), "invalid SHA-256")?;
    Ok(manifest::Entry {
        file: rank as u64,
        digest_high: u128::from_str_radix(&sha[7..39], 16)?,
        digest_low: u128::from_str_radix(&sha[39..], 16)?,
    })
}
fn verify(root: &Path, expected: &str) -> Result<()> {
    let sums = std::io::read_to_string(file(root, "SHA256SUMS")?)?;
    require(
        hash(sums.as_bytes()) == expected && sums.ends_with('\n'),
        "SHA256SUMS identity",
    )?;
    let m = metadata(root, "release-manifest.v1.json")?;
    validate_metadata(root, &m, expected)?;
    let src = &m["source"];
    let artifacts = &m["artifacts"];
    shape(
        artifacts,
        "source_snapshot truth_graph raw_lean_report truth_export blueprint_index",
        "",
    )?;
    let mut rows = Vec::new();
    for (name, detail) in artifacts.as_object().unwrap() {
        shape(detail, "file sha256", "")?;
        rows.push((string(detail, "file")?, name, string(detail, "sha256")?));
    }
    rows.sort_by(|a, b| canonical::ordinal(a.0, b.0));
    let mut requested = Vec::new();
    let mut listed = Vec::new();
    for line in sums.split_terminator('\n') {
        let (sha, path) = line.split_once("  ").ok_or("invalid sums row")?;
        require(!path.starts_with(' '), "invalid sums path")?;
        let rank = rows
            .iter()
            .position(|r| r.0 == path)
            .ok_or("unknown sums path")?;
        listed.push(entry(rank, &format!("sha256:{sha}"))?);
    }
    for (i, (_, _, sha)) in rows.iter().enumerate() {
        requested.push(entry(i, sha)?)
    }
    require(
        manifest::complete(&requested, &listed),
        "inconsistent SHA256SUMS membership",
    )?;
    let mut observed = Vec::new();
    let mut measured = std::collections::HashMap::new();
    let mut snapshot_digests = Value::Null;
    let mut export = models::Evidence::default();
    let mut graph = models::Evidence::default();
    // Read the report last. Its declarations can precede the module identity.
    for (i, (path, kind, _)) in rows
        .iter()
        .enumerate()
        .filter(|(_, r)| r.1 != "raw_lean_report")
    {
        let sha = match kind.as_str() {
            "blueprint_index" => report::hash_file(file(root, path)?)?,
            "source_snapshot" => {
                let bytes = read(root, path)?;
                let snapshot = serde_json::from_slice::<Metadata>(&bytes)?.0;
                shape(&snapshot,"schema source_repo source_commit source_tree lean_toolchain mathlib_rev producer_package_commit truth_graph_sha256 raw_lean_report_sha256 dag_md_sha256 declarations_sha256","")?;
                revision(&snapshot, src)?;
                require(
                    snapshot["source_repo"] == src["source_repo"]
                        && snapshot["schema"] == "source-snapshot"
                        && snapshot["lean_toolchain"].is_string()
                        && oid(string(&snapshot, "mathlib_rev")?)
                        && oid(string(&snapshot, "producer_package_commit")?)
                        && digest(string(&snapshot, "dag_md_sha256")?),
                    "invalid source snapshot",
                )?;
                snapshot_digests = snapshot;
                hash(&bytes)
            }
            _ => {
                let bytes = read(root, path)?;
                let v: Value = serde_json::from_slice(&bytes)?;
                require(canonical::bytes(&v) == bytes, "noncanonical artifact")?;
                if kind.as_str() == "truth_export" {
                    revision(&v, src)?;
                    export = models::export(&v)?
                } else {
                    graph = models::graph(&v)?
                }
                hash(&bytes)
            }
        };
        observed.push(entry(i, &sha)?);
        measured.insert(kind.as_str(), sha);
    }
    let rank = rows.iter().position(|r| r.1 == "raw_lean_report").unwrap();
    let (raw, evidence) = report::measure(file(root, rows[rank].0)?, &export.addresses)?;
    observed.insert(rank, entry(rank, &raw)?);
    require(
        binding::coherent(
            manifest::complete(&requested, &observed),
            evidence,
            graph.markers == export.markers,
            graph.pairs == export.pairs,
            measured["truth_graph"].as_bytes(),
            string(&snapshot_digests, "truth_graph_sha256")?.as_bytes(),
            measured["truth_export"].as_bytes(),
            string(&snapshot_digests, "declarations_sha256")?.as_bytes(),
            raw.as_bytes(),
            string(&snapshot_digests, "raw_lean_report_sha256")?.as_bytes(),
        ),
        "inconsistent Truth release",
    )
}

fn main() -> std::process::ExitCode {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    if let [root, expected] = args.as_slice() {
        if let Some(expected) = expected.to_str() {
            match verify(Path::new(root), expected) {
                Ok(()) => {
                    println!("{expected}");
                    return std::process::ExitCode::SUCCESS;
                }
                Err(e) => eprintln!("{e}"),
            }
        }
    } else {
        eprintln!("usage: truth-verify BUNDLE_DIRECTORY EXPECTED_SHA256_DIGEST")
    }
    std::process::ExitCode::from(2)
}
