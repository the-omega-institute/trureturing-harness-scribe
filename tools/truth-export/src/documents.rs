use crate::{bundle_policy, canonical::ordinal, Result};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::{HashMap, HashSet};
use std::io::{Read, Write};

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    documents: HashMap<String, String>,
    describes: Vec<(String, String, Option<String>)>,
    formal: HashSet<String>,
    edges: Vec<Edge>,
}

#[derive(Deserialize)]
#[serde(tag = "kind", rename_all = "snake_case", deny_unknown_fields)]
enum Edge {
    Dependency {
        source: String,
        target: String,
    },
    Narrative {
        source: String,
        target: String,
        describe: Option<String>,
    },
    Anchor {
        source: String,
        target: String,
        describe: Option<String>,
        formal: String,
        resolved: bool,
    },
}

#[derive(Serialize, Debug)]
struct Projection {
    request: String,
    dependencies: Vec<(String, String)>,
    narratives: Vec<(String, String)>,
    anchors: Vec<(String, String, Option<String>, String, String)>,
    unresolved: usize,
}

fn project(bytes: &[u8]) -> Result<Projection> {
    let input: Request = serde_json::from_slice(bytes)?;
    let mut describes = HashMap::new();
    for (doc, id, target) in &input.describes {
        if !input.documents.contains_key(doc)
            || describes.insert((doc, id), target.as_deref()).is_some()
        {
            return Err("invalid describe identity".into());
        }
    }
    let path = |gid: &String| {
        input
            .documents
            .get(gid)
            .ok_or("unknown document edge source")
    };
    let mut result = Projection {
        request: format!("{:x}", Sha256::digest(bytes)),
        dependencies: Vec::new(),
        narratives: Vec::new(),
        anchors: Vec::new(),
        unresolved: 0,
    };
    for edge in input.edges {
        match edge {
            Edge::Dependency { source, target } => {
                let from = path(&source)?;
                if let Some(to) = input.documents.get(&target) {
                    result.dependencies.push((to.clone(), from.clone()));
                } else {
                    result.unresolved += 1;
                }
            }
            Edge::Narrative {
                source,
                target,
                describe,
            } => {
                let from = path(&source)?;
                let exists = describe
                    .as_ref()
                    .is_some_and(|id| describes.contains_key(&(&target, id)));
                if bundle_policy::document_reference(
                    input.documents.contains_key(&target),
                    describe.is_some(),
                    exists,
                ) {
                    let mut to = path(&target)?.clone();
                    if let Some(id) = describe {
                        to.push_str("#describe/");
                        to.push_str(&id);
                    }
                    result.narratives.push((from.clone(), to));
                } else {
                    result.unresolved += 1;
                }
            }
            Edge::Anchor {
                source,
                target,
                describe,
                formal,
                resolved,
            } => {
                let from = path(&source)?;
                let same = describe.as_ref().is_some_and(|id| {
                    describes.get(&(&source, id)) == Some(&Some(target.as_str()))
                });
                if bundle_policy::truth_anchor(
                    input.formal.contains(&formal),
                    resolved,
                    describe.is_some(),
                    same,
                ) {
                    result
                        .anchors
                        .push((from.clone(), source, describe, target, formal));
                } else {
                    result.unresolved += 1;
                }
            }
        }
    }
    for edges in [&mut result.dependencies, &mut result.narratives] {
        edges.sort_by(|a, b| ordinal(&a.0, &b.0).then_with(|| ordinal(&a.1, &b.1)));
    }
    result.anchors.sort_by(|a, b| {
        ordinal(&a.0, &b.0)
            .then_with(|| match (&a.2, &b.2) {
                (Some(left), Some(right)) => ordinal(left, right),
                _ => a.2.is_some().cmp(&b.2.is_some()),
            })
            .then_with(|| ordinal(&a.3, &b.3))
    });
    Ok(result)
}

pub fn write(mut input: impl Read, output: impl Write) -> Result<()> {
    let mut bytes = Vec::new();
    input.read_to_end(&mut bytes)?;
    serde_json::to_writer(output, &project(&bytes)?)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn references_preserve_direction_and_omit_unresolved_edges() {
        let input = json!({
        "documents":{"a":"a.md","b":"b.md"},"formal":["b.lean"],"describes":[["a","id","formal"]],
        "edges":[
            {"kind":"dependency","source":"a","target":"b"},
            {"kind":"dependency","source":"a","target":"missing"},
            {"kind":"narrative","source":"a","target":"a","describe":"id"},
            {"kind":"narrative","source":"a","target":"b","describe":"absent"},
            {"kind":"anchor","source":"a","target":"formal","formal":"b.lean","resolved":true,"describe":"id"},
            {"kind":"anchor","source":"a","target":"formal","formal":"b.lean","resolved":true},
            {"kind":"anchor","source":"a","target":"wrong","formal":"b.lean","resolved":true,"describe":"id"},
            {"kind":"anchor","source":"a","target":"formal","formal":"other.lean","resolved":true},
            {"kind":"anchor","source":"a","target":"formal","formal":"b.lean","resolved":false}
        ]});
        let result = project(input.to_string().as_bytes()).unwrap();
        assert_eq!(
            result.dependencies,
            vec![("b.md".to_owned(), "a.md".to_owned())]
        );
        assert_eq!(
            result.narratives,
            vec![("a.md".to_owned(), "a.md#describe/id".to_owned())]
        );
        assert_eq!(result.anchors.len(), 2);
        assert_eq!(result.anchors[0].2, None);
        assert_eq!(result.anchors[1].2.as_deref(), Some("id"));
        assert_eq!(result.unresolved, 5);
    }
}
