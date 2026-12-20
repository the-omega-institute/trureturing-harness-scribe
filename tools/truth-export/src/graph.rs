use crate::{bundle_policy, canonical, Result};
use serde::Deserialize;
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::io::{Read, Write};

const OMEGA: &str = "omega_only_axiom_free_declarations";
const STRICT: &str = "strict_omega_declarations";

fn append(hash: &mut Sha256, bytes: &[u8]) -> Result<()> {
    hash.update(i32::try_from(bytes.len())?.to_le_bytes());
    hash.update(bytes);
    Ok(())
}

pub fn digest(input: impl Read, mut output: impl Write) -> Result<()> {
    let mut rows: Vec<(String, bool, String)> = serde_json::from_reader(input)?;
    rows.sort_by(|a, b| canonical::ordinal(&a.0, &b.0));
    let marker = Sha256::digest(b"scribe-generated-projection-v1");
    let mut hash = Sha256::new();
    append(&mut hash, b"repository-snapshot-v1")?;
    for (path, generated, raw) in rows {
        append(&mut hash, path.as_bytes())?;
        let mut original = [0; 32];
        if !generated {
            if raw.len() != 64 || !raw.is_ascii() {
                return Err("Snapshot content hashes must be raw SHA256 bytes.".into());
            }
            for (i, byte) in original.iter_mut().enumerate() {
                *byte = u8::from_str_radix(&raw[2 * i..2 * i + 2], 16)?;
            }
        }
        append(
            &mut hash,
            bundle_policy::content_hash(generated, &marker, &original),
        )?;
    }
    write!(output, "sha256:{:x}", hash.finalize())?;
    Ok(())
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    graph: Value,
    declarations: HashMap<String, Vec<Value>>,
    reused: HashMap<String, Value>,
}

fn mark(node: &mut Value, previous: Option<Value>, declarations: Vec<Value>) -> Result<()> {
    let mut omega = Vec::new();
    let mut strict = Vec::new();
    if previous.is_none() {
        for d in declarations {
            if d["omega_only_axiom_free"] == true {
                omega.push(json!({
                    "declaration_name_key":d["declaration_name_key"],
                    "kind":d["kind"],
                    "statement_id":d["statement_id"],
                }));
            }
            if !d["strict_omega"].is_null() {
                strict.push(d);
            }
        }
    }
    let (has_omega, has_strict) = bundle_policy::graph_markers(
        previous.is_some(),
        previous.as_ref().is_some_and(|p| !p[OMEGA].is_null()),
        previous.as_ref().is_some_and(|p| !p[STRICT].is_null()),
        !omega.is_empty(),
        !strict.is_empty(),
    );
    if let Some(mut prior) = previous {
        if prior["repo_path"] != node["repo_path"] {
            return Err("reused declaration markers belong to another path".into());
        }
        if has_omega {
            node[OMEGA] = prior[OMEGA].take();
        }
        if has_strict {
            node[STRICT] = prior[STRICT].take();
        }
    } else {
        if has_omega {
            node[OMEGA] = Value::Array(omega);
        }
        if has_strict {
            node[STRICT] = Value::Array(strict);
        }
    }
    Ok(())
}

pub fn write(input: impl Read, mut output: impl Write) -> Result<()> {
    let mut request: Request = serde_json::from_reader(input)?;
    let nodes = request.graph["truth"]["nodes"]
        .as_array_mut()
        .ok_or("missing graph nodes")?;
    for node in nodes {
        let path = node["repo_path"].as_str().ok_or("missing graph path")?;
        let previous = request.reused.remove(path);
        let declarations = request.declarations.remove(path).unwrap_or_default();
        mark(node, previous, declarations)?;
    }
    if !request.reused.is_empty() || !request.declarations.is_empty() {
        return Err("declaration source outside graph".into());
    }
    output.write_all(&canonical::bytes(&request.graph))?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn projection_bytes_are_excluded_but_paths_and_order_are_bound() {
        let mut a = Vec::new();
        let mut b = Vec::new();
        digest(br#"[["b",true,"aa"],["a",true,""]]"#.as_slice(), &mut a).unwrap();
        digest(br#"[["a",true,""],["b",true,"bb"]]"#.as_slice(), &mut b).unwrap();
        assert_eq!(a, b);
        assert!(digest(br#"[["a",false,"aa"]]"#.as_slice(), &mut b).is_err());
    }

    #[test]
    fn measured_and_paired_are_independent_and_prior_absence_wins() {
        let value = json!({"declaration_name_key":"k","kind":"def","statement_id":"s",
            "omega_only_axiom_free":true,"strict_omega":{"evidence":"pair"}});
        let mut node = json!({"repo_path":"x"});
        mark(&mut node, None, vec![value.clone()]).unwrap();
        assert_eq!(node[STRICT][0], value);
        assert_eq!(
            node[OMEGA][0],
            json!({"declaration_name_key":"k","kind":"def","statement_id":"s"})
        );
        let mut empty = json!({"repo_path":"x"});
        mark(&mut empty, Some(json!({"repo_path":"x"})), vec![value]).unwrap();
        assert!(empty.get(OMEGA).is_none() && empty.get(STRICT).is_none());
        assert!(mark(&mut empty, Some(json!({"repo_path":"y"})), vec![]).is_err());
    }
}
