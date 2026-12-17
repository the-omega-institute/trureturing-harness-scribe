mod bundle;
mod bundle_policy;
mod canonical;
mod documents;
mod graph;
mod index_reuse;
mod markers;
mod snapshot;
mod topology;

use canonical::ordinal;
use serde::Deserialize;
use serde_json::{json, Map, Value};
use sha2::{Digest, Sha256};
use std::collections::{BTreeSet, HashMap, HashSet};
use std::fs::{self, File};
use std::io::{BufReader, Write};
use std::path::{Component, Path};
use std::{env, error::Error, process};

type Result<T> = std::result::Result<T, Box<dyn Error>>;

#[derive(Deserialize)]
struct Graph {
    truth: GraphTruth,
}
#[derive(Deserialize)]
struct GraphTruth {
    nodes: Vec<GraphNode>,
    edges: Vec<Edge>,
}
#[derive(Deserialize)]
struct GraphNode {
    repo_path: String,
    state: String,
}
#[derive(Deserialize)]
struct Edge {
    dependency: String,
    dependent: String,
}
#[derive(Deserialize)]
struct Report {
    modules: Vec<Row>,
}
#[derive(Deserialize)]
struct Row {
    source_path: String,
    declarations: Vec<Declaration>,
}
#[derive(Deserialize)]
struct Declaration {
    axioms: Vec<String>,
    include_in_statement: bool,
    kind: String,
    name_key: String,
    statement_id: String,
    type_sha256: String,
}
#[derive(Deserialize)]
struct Frozen {
    statement_id: String,
    #[serde(default)]
    declarations: Vec<Annotation>,
}
#[derive(Deserialize)]
struct Annotation {
    declaration_name_key: String,
    kind: String,
    libraries: Option<Vec<String>>,
    axioms: Option<Vec<String>>,
    strict_omega: Option<Value>,
}

fn tagged(domain: &[u8], value: &Value) -> String {
    let mut h = Sha256::new();
    h.update(domain);
    h.update(canonical::bytes(value));
    format!("sha256:{:x}", h.finalize())
}

fn module_path(path: &str) -> bool {
    path.ends_with(".lean")
        && !path.contains('\\')
        && !path.chars().any(char::is_control)
        && path
            .split('/')
            .all(|p| !p.is_empty() && p != "." && p != "..")
        && Path::new(path)
            .components()
            .all(|c| matches!(c, Component::Normal(_)))
}

fn project(row: Row, ids: Vec<String>, state_root: &Path) -> Result<(String, Value)> {
    let path = row.source_path;
    let mut axioms = BTreeSet::new();
    let mut declared = Vec::new();
    for decl in row.declarations {
        axioms.extend(decl.axioms.iter().cloned());
        if decl.include_in_statement {
            declared.push(decl);
        }
    }
    declared.sort_by(|a, b| {
        ordinal(&a.name_key, &b.name_key)
            .then_with(|| ordinal(&a.kind, &b.kind))
            .then_with(|| ordinal(&a.statement_id, &b.statement_id))
    });
    let statements: Vec<_> = declared
        .iter()
        .map(|d| json!({"kind":d.kind, "name_key":d.name_key,"statement_id":d.statement_id}))
        .collect();
    let statement = tagged(
        b"trureturing:statement:v1\0",
        &json!({"declarations":statements,"module_path":path,"schema":"module-statement-v1"}),
    );
    let node_id = tagged(
        b"trureturing:frozen-node:v2\0",
        &json!({"module_path":path,"prerequisite_frozen_node_ids":ids,"schema":"frozen-node-v2","statement_id":statement}),
    );
    let state = match File::open(state_root.join(format!("{path}.json"))) {
        Ok(file) => Some(serde_json::from_reader::<_, Frozen>(BufReader::new(file))?),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => None,
        Err(e) => return Err(e.into()),
    };
    let freeze_status = if state.is_some() {
        "frozen"
    } else {
        "proven-not-yet-frozen"
    };
    let mut annotations = HashMap::new();
    if let Some(record) = state.filter(|s| s.statement_id == statement) {
        for a in record.declarations {
            let key = (a.declaration_name_key.clone(), a.kind.clone());
            if annotations.insert(key, a).is_some() {
                return Err(format!("duplicate frozen declaration in {path}").into());
            }
        }
    }
    declared.sort_by(|a, b| {
        ordinal(&a.name_key, &b.name_key).then_with(|| ordinal(&a.statement_id, &b.statement_id))
    });
    let mut declarations = Vec::new();
    for d in declared {
        let mut entry = Map::from_iter([
            ("declaration_name_key".into(), json!(d.name_key)),
            ("kind".into(), json!(d.kind)),
            ("statement_id".into(), json!(d.statement_id)),
        ]);
        if let Some(a) = annotations.remove(&(d.name_key.clone(), d.kind.clone())) {
            let marker = markers::omega_only_axiom_free(
                a.libraries.as_deref().unwrap_or_default(),
                a.axioms.as_ref().is_some_and(Vec::is_empty),
            );
            if marker {
                entry.insert("omega_only_axiom_free".into(), Value::Bool(true));
            }
            if let Some(ls) = a.libraries {
                entry.insert("libraries".into(), json!(ls));
            }
            if let Some(ax) = a.axioms {
                entry.insert("axioms".into(), json!(ax));
            }
            if let Some(strict) = a.strict_omega {
                if strict["declaration_name_key"] != d.name_key
                    || strict["kind"] != d.kind
                    || strict["official_statement_type_address"] != d.type_sha256
                {
                    return Err(format!(
                        "strict Omega statement disagrees with the official report in {path}"
                    )
                    .into());
                }
                entry.insert("strict_omega".into(), strict);
            }
        }
        declarations.push(Value::Object(entry));
    }
    if annotations.values().any(|v| v.strict_omega.is_some()) {
        return Err(format!("unmatched strict Omega declaration in {path}").into());
    }
    let mut closure: Vec<_> = axioms.into_iter().collect();
    closure.sort_unstable_by(|a, b| ordinal(a, b));
    Ok((
        node_id.clone(),
        json!({"repo_path":path,"node_axiom_closure":closure,"declarations":declarations,"frozen_node_id":node_id,"freeze_status":freeze_status,"prerequisite_frozen_node_ids":ids}),
    ))
}

fn read<T: serde::de::DeserializeOwned>(path: &str) -> Result<T> {
    Ok(serde_json::from_reader(BufReader::new(File::open(path)?))?)
}

fn oid(s: &str) -> bool {
    matches!(s.len(), 40 | 64)
        && s.bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
}

fn run() -> Result<()> {
    let args: Vec<_> = env::args().skip(1).collect();
    if args == ["documents"] {
        return documents::write(std::io::stdin().lock(), std::io::stdout().lock());
    }
    if args == ["topology"] {
        return topology::write(std::io::stdin().lock(), std::io::stdout().lock());
    }
    if args == ["graph-digest"] {
        return graph::digest(std::io::stdin().lock(), std::io::stdout().lock());
    }
    if args == ["graph"] {
        return graph::write(std::io::stdin().lock(), std::io::stdout().lock());
    }
    if args == ["index-reuse"] {
        return index_reuse::write(std::io::stdin().lock(), std::io::stdout().lock());
    }
    if args == ["snapshot"] {
        return snapshot::write(std::io::stdin().lock(), std::io::stdout().lock());
    }
    if let [op, directory] = args.as_slice() {
        if op == "bundle" {
            return bundle::write(Path::new(directory), std::io::stdin().lock());
        }
    }
    let [state, graph, report, source, tree, output] = args.as_slice() else {
        return Err("usage: trureturing-truth-export FROZEN_STATE TRUTH_GRAPH RAW_LEAN_REPORT SOURCE_COMMIT SOURCE_TREE OUTPUT".into());
    };
    if !(oid(source) && oid(tree) && source.len() == tree.len()) {
        return Err("invalid source commit or tree".into());
    }
    let state = Path::new(state);
    if !state.is_dir() {
        return Err("immutable frozen state directory missing".into());
    }
    let graph: Graph = read(graph)?;
    let mut nodes = HashSet::new();
    let mut closed = HashSet::new();
    for n in graph.truth.nodes {
        if !module_path(&n.repo_path) || !nodes.insert(n.repo_path.clone()) {
            return Err("invalid or duplicate truth graph path".into());
        }
        match n.state.as_str() {
            "closed" => {
                closed.insert(n.repo_path);
            }
            "open" | "tail" | "semantic" => (),
            _ => return Err("invalid truth graph state".into()),
        }
    }
    let mut prereqs = HashMap::<String, Vec<String>>::new();
    let mut dependents = HashMap::<String, Vec<String>>::new();
    for e in graph.truth.edges {
        if !nodes.contains(&e.dependent) || !nodes.contains(&e.dependency) {
            return Err("missing graph edge endpoint".into());
        }
        if closed.contains(&e.dependent) {
            if !closed.contains(&e.dependency) {
                return Err("closed module depends on an unclosed module".into());
            }
            dependents
                .entry(e.dependency.clone())
                .or_default()
                .push(e.dependent.clone());
            prereqs.entry(e.dependent).or_default().push(e.dependency);
        }
    }
    let expected = closed.len();
    let mut waiting: HashMap<String, usize> =
        prereqs.iter().map(|(p, l)| (p.clone(), l.len())).collect();
    let mut ready: Vec<_> = closed
        .iter()
        .filter(|k| !waiting.contains_key(*k))
        .cloned()
        .collect();
    let mut rows = HashMap::new();
    let lean: Report = if report == "-" {
        serde_json::from_reader(BufReader::new(std::io::stdin().lock()))?
    } else {
        read(report)?
    };
    for row in lean.modules {
        if closed.contains(&row.source_path) && rows.insert(row.source_path.clone(), row).is_some()
        {
            return Err("duplicate Lean report module".into());
        }
    }
    let mut identities = HashMap::<String, String>::new();
    let mut exported = Vec::with_capacity(expected);
    while let Some(path) = ready.pop() {
        let row = rows
            .remove(&path)
            .ok_or_else(|| format!("missing Lean report module {path}"))?;
        let mut ids: Vec<_> = prereqs
            .remove(&path)
            .unwrap_or_default()
            .iter()
            .map(|p| identities[p].clone())
            .collect();
        ids.sort_unstable();
        if ids.windows(2).any(|w| w[0] == w[1]) {
            return Err("duplicate prerequisites".into());
        }
        let (id, node) = project(row, ids, state)?;
        identities.insert(path.clone(), id);
        exported.push((path.clone(), node));
        for dependent in dependents.remove(&path).unwrap_or_default() {
            let left = waiting.get_mut(&dependent).unwrap();
            *left -= 1;
            if *left == 0 {
                ready.push(dependent);
            }
        }
    }
    if exported.len() != expected {
        return Err("cyclic or incomplete closed graph".into());
    }
    exported.sort_unstable_by(|(a, _), (b, _)| ordinal(a, b));
    let root = json!({"dialect":"stratalint.truth-export.v2","nodes":exported.into_iter().map(|(_,v)|v).collect::<Vec<_>>(),"producer":"TruthExportCommand","schema":"stratalint.truth-export","schema_version":2,"source_commit":source,"source_tree":tree});
    let data = canonical::bytes(&root);
    let mut file = fs::OpenOptions::new()
        .create_new(true)
        .write(true)
        .open(output)?;
    file.write_all(&data)?;
    println!("exported {expected} closed modules");
    Ok(())
}

fn main() {
    if let Err(e) = run() {
        eprintln!("truth-export: {e}");
        process::exit(2);
    }
}
