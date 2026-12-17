use crate::{bundle_policy, canonical, Result};
use serde::Deserialize;
use serde_json::{json, Value};
use std::io::{Read, Write};

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    source_repo: String,
    source_commit: String,
    source_tree: String,
    producer_package_commit: String,
    toolchain: Option<String>,
    manifest: Option<String>,
    truth_graph_sha256: String,
    raw_lean_report_sha256: String,
    dag_md_sha256: String,
    declarations_sha256: String,
}

fn toolchain(text: Option<&str>) -> Result<&str> {
    let text = text.ok_or("immutable revision is missing lean-toolchain.")?;
    let line = text.strip_suffix('\n').unwrap_or(text);
    let cr = line.contains('\r');
    if !bundle_policy::valid_toolchain(line.trim().is_empty(), line.contains('\n'), cr) {
        if cr {
            return Err("lean-toolchain contains CR bytes.".into());
        }
        return Err("lean-toolchain must contain exactly one non-empty line.".into());
    }
    Ok(line)
}

fn mathlib(text: Option<&str>) -> Result<String> {
    let text = text.ok_or("immutable revision is missing lake-manifest.json.")?;
    let manifest: Value =
        serde_json::from_str(text).map_err(|_| "lake-manifest.json is invalid JSON.")?;
    let packages = manifest
        .get("packages")
        .and_then(Value::as_array)
        .ok_or("lake-manifest.json packages must be an array.")?;
    let mut matches = packages
        .iter()
        .filter(|p| p.get("name").and_then(Value::as_str) == Some("mathlib"));
    let first = matches.next();
    let revision = first
        .and_then(|p| p.get("rev"))
        .and_then(Value::as_str)
        .unwrap_or("");
    if !bundle_policy::unique_mathlib(
        usize::from(first.is_some()) + matches.count(),
        !revision.trim().is_empty(),
    ) {
        return Err(
            "lake-manifest.json must contain exactly one mathlib package with a rev.".into(),
        );
    }
    Ok(revision.to_owned())
}

pub fn write(input: impl Read, mut output: impl Write) -> Result<()> {
    let request: Request = serde_json::from_reader(input)?;
    let lean = toolchain(request.toolchain.as_deref())?;
    let rev = mathlib(request.manifest.as_deref())?;
    let tree = request
        .source_tree
        .split_once(':')
        .map_or(request.source_tree.as_str(), |(_, value)| value);
    let snapshot = json!({
        "schema": "source-snapshot",
        "source_repo": request.source_repo,
        "source_commit": request.source_commit,
        "source_tree": tree,
        "producer_package_commit": request.producer_package_commit,
        "lean_toolchain": lean,
        "mathlib_rev": rev,
        "truth_graph_sha256": request.truth_graph_sha256,
        "raw_lean_report_sha256": request.raw_lean_report_sha256,
        "dag_md_sha256": request.dag_md_sha256,
        "declarations_sha256": request.declarations_sha256,
    });
    output.write_all(&canonical::bytes(&snapshot))?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::{mathlib, toolchain};

    #[test]
    fn toolchain_preserves_content_and_only_strips_one_newline() {
        assert_eq!(toolchain(Some("x \n")).unwrap(), "x ");
        assert_eq!(toolchain(Some("x")).unwrap(), "x");
        for value in [
            None,
            Some(""),
            Some(" \n"),
            Some("x\n\n"),
            Some("x\ny"),
            Some("x\r\n"),
        ] {
            assert!(toolchain(value).is_err());
        }
    }

    #[test]
    fn manifest_requires_exactly_one_named_package_and_nonblank_revision() {
        let one = r#"{"packages":[0,{"name":"mathlib","rev":"abc"},{"name":"lib"}]}"#;
        assert_eq!(mathlib(Some(one)).unwrap(), "abc");
        for manifest in [
            None,
            Some("{"),
            Some("{}"),
            Some(r#"{"packages":null}"#),
            Some(r#"{"packages":[]}"#),
            Some(r#"{"packages":[{"name":"mathlib","rev":" "}]}"#),
            Some(r#"{"packages":[{"name":"mathlib","rev":7}]}"#),
            Some(r#"{"packages":[{"name":"mathlib","rev":"a"},{"name":"mathlib"}]}"#),
        ] {
            assert!(mathlib(manifest).is_err());
        }
    }
}
