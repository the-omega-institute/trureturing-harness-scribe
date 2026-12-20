//! Wire constraints and evidence shared between graph and export.
use super::{array, canonical::ordinal, digest, report::Addresses, require, shape, string, Result};
use serde_json::Value;
use std::collections::{HashMap, HashSet};

#[derive(Default)]
pub(super) struct Evidence {
    pub markers: Vec<(String, String, String, String)>,
    pub pairs: Vec<(String, Value)>,
    pub addresses: Addresses,
}
fn strings<'a>(row: &'a Value, key: &str, annotation: bool) -> Result<Vec<&'a str>> {
    let mut list = Vec::new();
    for v in array(row, key)? {
        let s = v.as_str().ok_or("expected string array")?;
        if annotation {
            require(
                !s.trim().is_empty() && !s.chars().any(char::is_control),
                "invalid annotation",
            )?
        }
        list.push(s)
    }
    require(
        list.windows(2)
            .all(|pair| ordinal(pair[0], pair[1]).is_lt()),
        "unordered values",
    )?;
    Ok(list)
}
fn sorted<'a>(row: &'a Value, key: &str, fields: &[&str]) -> Result<&'a [Value]> {
    let rows = array(row, key)?;
    let mut prev = None::<String>;
    for v in rows {
        let current = fields
            .iter()
            .map(|key| v[key].as_str().unwrap_or(""))
            .collect::<Vec<_>>()
            .join("\0");
        require(
            prev.as_ref()
                .is_none_or(|last| ordinal(last, &current).is_lt()),
            "unordered graph or export",
        )?;
        prev = Some(current)
    }
    Ok(rows)
}
fn declaration(v: &Value, path: &str, frozen: bool, output: &mut Evidence) -> Result<()> {
    shape(
        v,
        "declaration_name_key kind statement_id",
        "libraries axioms strict_omega omega_only_axiom_free",
    )?;
    let (name, kind, id) = (
        string(v, "declaration_name_key")?,
        string(v, "kind")?,
        string(v, "statement_id")?,
    );
    require(
        matches!(
            kind,
            "axiom"
                | "constructor"
                | "def"
                | "inductive"
                | "opaque"
                | "quotient"
                | "recursor"
                | "theorem"
        ) && digest(id),
        "invalid declaration",
    )?;
    let annotation = |key: &str| v.get(key).map(|_| strings(v, key, true)).transpose();
    let (libs, axioms) = (annotation("libraries")?, annotation("axioms")?);
    require(
        frozen || (libs.is_none() && axioms.is_none()),
        "unfrozen annotation",
    )?;
    let marker = libs.as_ref().is_some_and(|list| {
        !list.is_empty() && list.iter().all(|s| matches!(*s, "OmegaInit" | "OmegaMath"))
    }) && axioms.as_ref().is_some_and(Vec::is_empty);
    require(
        if marker {
            v["omega_only_axiom_free"] == true
        } else {
            v.get("omega_only_axiom_free").is_none()
        },
        "incorrect Omega annotation",
    )?;
    if marker {
        output
            .markers
            .push((path.into(), name.into(), kind.into(), id.into()))
    }
    if let Some(strict) = v.get("strict_omega") {
        shape(strict,"declaration_name_key kind statement_type_address official_statement_type_address libraries axioms","")?;
        require(
            libs.is_some()
                && axioms.is_some()
                && !name.is_empty()
                && strict["declaration_name_key"] == name
                && strict["kind"] == kind,
            "strict declaration identity",
        )?;
        strings(strict, "libraries", true)?;
        require(
            strings(strict, "axioms", true)?
                .iter()
                .all(|s| matches!(*s, "Classical.choice" | "Quot.sound" | "propext")),
            "invalid strict axiom",
        )?;
        let address = string(strict, "official_statement_type_address")?;
        require(
            digest(address) && digest(string(strict, "statement_type_address")?),
            "invalid strict address",
        )?;
        require(
            output
                .addresses
                .entry(path.into())
                .or_default()
                .insert((name.into(), kind.into()), address.into())
                .is_none(),
            "duplicate strict declaration",
        )?;
        output.pairs.push((path.into(), v.clone()));
    }
    Ok(())
}

pub(super) fn export(v: &Value) -> Result<Evidence> {
    shape(
        v,
        "schema schema_version dialect producer nodes source_commit source_tree",
        "",
    )?;
    require(
        v["schema"] == "stratalint.truth-export"
            && v["schema_version"] == 2
            && v["dialect"] == "stratalint.truth-export.v2"
            && v["producer"] == "TruthExportCommand",
        "invalid export schema",
    )?;
    let mut evidence = Evidence::default();
    let mut waiting = HashMap::new();
    let mut dependents: HashMap<&str, Vec<&str>> = HashMap::new();
    let mut ready = Vec::new();
    let mut paths = HashSet::new();
    for row in sorted(v, "nodes", &["repo_path", "frozen_node_id"])? {
        shape(row,"repo_path frozen_node_id freeze_status node_axiom_closure prerequisite_frozen_node_ids declarations","")?;
        let (path, id) = (string(row, "repo_path")?, string(row, "frozen_node_id")?);
        require(
            path.ends_with(".lean")
                && !path.contains('\\')
                && !path.chars().any(char::is_control)
                && path.split('/').all(|s| !matches!(s, "" | "." | ".."))
                && paths.insert(path),
            "invalid or duplicate export path",
        )?;
        require(
            matches!(
                string(row, "freeze_status")?,
                "frozen" | "proven-not-yet-frozen"
            ),
            "invalid freeze status",
        )?;
        strings(row, "node_axiom_closure", false)?;
        let mut prev: Option<(&str, &str)> = None;
        for decl in array(row, "declarations")? {
            declaration(decl, path, row["freeze_status"] == "frozen", &mut evidence)?;
            let (name, statement) = (
                string(decl, "declaration_name_key")?,
                string(decl, "statement_id")?,
            );
            require(
                prev.is_none_or(|(n, s)| {
                    ordinal(n, name).then_with(|| ordinal(s, statement)).is_lt()
                }),
                "unordered declarations",
            )?;
            prev = Some((name, statement));
        }
        let deps = strings(row, "prerequisite_frozen_node_ids", false)?;
        require(
            digest(id) && waiting.insert(id, deps.len()).is_none(),
            "invalid frozen id",
        )?;
        if deps.is_empty() {
            ready.push(id)
        }
        for dep in deps {
            dependents.entry(dep).or_default().push(id)
        }
    }
    // A dangling prerequisite and a cycle both leave an unsatisfied node.
    let mut processed = 0;
    while let Some(id) = ready.pop() {
        processed += 1;
        if let Some(list) = dependents.get(id) {
            for child in list {
                let n = waiting.get_mut(child).unwrap();
                *n -= 1;
                if *n == 0 {
                    ready.push(child)
                }
            }
        }
    }
    require(processed == waiting.len(), "unresolved frozen dependencies")?;
    Ok(evidence)
}
fn nullable<'a>(row: &'a Value, key: &str) -> Result<Option<&'a str>> {
    if row[key].is_null() {
        Ok(None)
    } else {
        string(row, key).map(Some)
    }
}
fn documents(graph: &Value, paths: &HashMap<&str, i64>) -> Result<()> {
    let docs = &graph["documents"];
    shape(docs, "document_nodes describe_nodes document_edges", "")?;
    let mut ids = HashMap::new();
    let mut gids = HashSet::new();
    for v in sorted(docs, "document_nodes", &["repo_path"])? {
        shape(v, "repo_path gid receipt", "")?;
        let gid = string(v, "gid")?;
        require(
            gids.insert(gid) && matches!(string(v, "receipt")?, "receipt-free" | "receipt-bound"),
            "invalid document identity",
        )?;
        ids.insert(string(v, "repo_path")?, gid);
    }
    let mut descriptions = HashMap::new();
    for row in sorted(docs, "describe_nodes", &["repo_path", "describe_id"])? {
        shape(
            row,
            "repo_path document_gid describe_id kind formula_provenance lean_declaration_gid",
            "",
        )?;
        let path = string(row, "repo_path")?;
        string(row, "kind")?;
        require(
            ids.get(path) == Some(&string(row, "document_gid")?)
                && matches!(
                    string(row, "formula_provenance")?,
                    "hand-authored" | "lean-derived"
                ),
            "invalid describe identity",
        )?;
        descriptions.insert(
            (path, string(row, "describe_id")?),
            nullable(row, "lean_declaration_gid")?,
        );
    }
    let edges = &docs["document_edges"];
    shape(edges, "dependency narrative_reference", "")?;
    for row in sorted(edges, "dependency", &["dependency", "dependent"])? {
        shape(row, "dependency dependent", "")?;
        require(
            ids.contains_key(string(row, "dependency")?)
                && ids.contains_key(string(row, "dependent")?),
            "invalid document edge",
        )?;
    }
    for row in sorted(edges, "narrative_reference", &["source", "target"])? {
        shape(row, "source target", "")?;
        require(
            ids.contains_key(string(row, "source")?)
                && ids.contains_key(string(row, "target")?.split('#').next().unwrap()),
            "invalid narrative edge",
        )?;
    }
    let joins = &graph["joins"];
    shape(joins, "truth_anchors", "")?;
    for row in sorted(
        joins,
        "truth_anchors",
        &["document_repo_path", "describe_id", "lean_declaration_gid"],
    )? {
        shape(row,"document_repo_path document_gid describe_id lean_declaration_gid formal_truth_repo_path","")?;
        let path = string(row, "document_repo_path")?;
        let declaration = string(row, "lean_declaration_gid")?;
        require(
            ids.get(path) == Some(&string(row, "document_gid")?)
                && paths.contains_key(string(row, "formal_truth_repo_path")?),
            "invalid anchor",
        )?;
        if let Some(id) = nullable(row, "describe_id")? {
            require(
                descriptions.get(&(path, id)) == Some(&Some(declaration)),
                "invalid describe anchor",
            )?;
        }
    }
    Ok(())
}

pub(super) fn graph(v: &Value) -> Result<Evidence> {
    shape(
        v,
        "schema schema_version provenance truth documents joins deferred_layers",
        "",
    )?;
    require(
        v["schema"] == "stratalint.truth-graph.v1"
            && v["schema_version"] == 1
            && v["deferred_layers"] == serde_json::json!(["digestion"]),
        "invalid graph schema",
    )?;
    let provenance = &v["provenance"];
    shape(
        provenance,
        "dependency_granularity lean_report_digest snapshot truth_root_sha256",
        "",
    )?;
    shape(&provenance["snapshot"], "materializer content_digest", "")?;
    require(
        provenance["dependency_granularity"] == "module-import"
            && provenance["snapshot"]["materializer"] == "repository-snapshot-v1",
        "invalid provenance",
    )?;
    string(&provenance["snapshot"], "content_digest")?;
    string(provenance, "lean_report_digest")?;
    string(provenance, "truth_root_sha256")?;
    let truth = &v["truth"];
    shape(truth, "nodes edges state_counts open_blockers", "")?;
    let mut evidence = Evidence::default();
    let mut counts = HashMap::<&str, u64>::new();
    let mut depths = HashMap::new();
    for row in sorted(truth, "nodes", &["repo_path"])? {
        shape(
            row,
            "repo_path gid module_name depth state",
            "omega_only_axiom_free_declarations strict_omega_declarations",
        )?;
        nullable(row, "gid")?;
        nullable(row, "module_name")?;
        let path = string(row, "repo_path")?;
        let state = string(row, "state")?;
        require(
            matches!(state, "closed" | "tail" | "open" | "semantic"),
            "invalid graph state",
        )?;
        *counts.entry(state).or_default() += 1;
        let depth = row["depth"].as_i64().ok_or("invalid graph depth")?;
        require((0..=i32::MAX as i64).contains(&depth), "invalid depth")?;
        depths.insert(path, depth);
        for key in [
            "omega_only_axiom_free_declarations",
            "strict_omega_declarations",
        ] {
            if row.get(key).is_none() {
                continue;
            }
            let rows = sorted(row, key, &["declaration_name_key", "statement_id"])?;
            require(
                !rows.is_empty() && state == "closed",
                "invalid graph evidence",
            )?;
            for d in rows {
                // Equality with validated export rows also checks their complete wire schema.
                if key == "strict_omega_declarations" {
                    evidence.pairs.push((path.into(), d.clone()))
                } else {
                    shape(d, "declaration_name_key kind statement_id", "")?;
                    evidence.markers.push((
                        path.into(),
                        string(d, "declaration_name_key")?.into(),
                        string(d, "kind")?.into(),
                        string(d, "statement_id")?.into(),
                    ));
                }
            }
        }
    }
    let totals = &truth["state_counts"];
    shape(totals, "closed open semantic tail", "")?;
    for key in ["closed", "open", "semantic", "tail"] {
        require(
            totals[key].as_u64() == Some(counts.get(key).copied().unwrap_or_default()),
            "invalid state counts",
        )?;
    }
    let mut expected = HashMap::new();
    for row in sorted(truth, "edges", &["dependency", "dependent"])? {
        shape(row, "dependency dependent", "")?;
        let upstream = depths
            .get(string(row, "dependency")?)
            .ok_or("unknown dependency")?;
        let path = string(row, "dependent")?;
        require(depths.contains_key(path), "unknown dependent")?;
        let entry = expected.entry(path).or_insert(0);
        *entry = (*entry).max(upstream + 1);
    }
    for (path, depth) in &depths {
        require(
            expected.get(path).unwrap_or(&0) == depth,
            "inconsistent depth",
        )?
    }
    for row in sorted(truth, "open_blockers", &["dependent", "dependency_module"])? {
        shape(row, "dependent dependency_module", "")?;
        string(row, "dependency_module")?;
        require(
            depths.contains_key(string(row, "dependent")?),
            "unknown blocker",
        )?;
    }
    documents(v, &depths)?;
    Ok(evidence)
}
