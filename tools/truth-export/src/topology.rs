use crate::{bundle_policy, canonical, Result};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::{BTreeSet, HashMap, VecDeque};
use std::io::{Read, Write};

// This projection uses accepted report imports. Frozen identities use source imports.
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Row {
    path: String,
    module: String,
    imports: Vec<String>,
}

#[derive(Debug, Serialize)]
struct Projection {
    request: String,
    edges: BTreeSet<(usize, usize)>,
    blockers: Vec<(usize, String)>,
    depths: Vec<u32>,
}

fn project(bytes: &[u8]) -> Result<Projection> {
    let rows: Vec<Row> = serde_json::from_slice(bytes)?;
    let mut by_module = HashMap::new();
    for (i, row) in rows.iter().enumerate() {
        if i > 0 && !canonical::ordinal(&rows[i - 1].path, &row.path).is_lt() {
            return Err("noncanonical projection paths".into());
        }
        if by_module.insert(row.module.as_str(), i).is_some() {
            return Err(format!("duplicate projection module: {}", row.module).into());
        }
    }
    let mut edges = BTreeSet::new();
    let mut blockers = Vec::new();
    for (dependent, row) in rows.iter().enumerate() {
        for module in &row.imports {
            let dependency = by_module.get(module.as_str());
            let managed = module == "D5" || module.starts_with("D5.") || module == "Trureturing";
            match bundle_policy::report_import(dependency.is_some(), managed) {
                0 => {
                    edges.insert((
                        *dependency.ok_or("missing projection dependency")?,
                        dependent,
                    ));
                }
                1 => blockers.push((dependent, module.clone())),
                _ => {}
            }
        }
    }
    blockers.sort_by(|a, b| a.0.cmp(&b.0).then_with(|| canonical::ordinal(&a.1, &b.1)));
    blockers.dedup();
    let mut incoming = vec![0usize; rows.len()];
    let mut next = vec![Vec::new(); rows.len()];
    for &(a, b) in &edges {
        incoming[b] += 1;
        next[a].push(b);
    }
    // The queue order never reaches the wire. Node indices are in UTF-16 path order.
    let mut ready: VecDeque<_> = (0..rows.len()).filter(|&i| incoming[i] == 0).collect();
    let mut depths = vec![0; rows.len()];
    let mut count = 0usize;
    while let Some(i) = ready.pop_front() {
        count += 1;
        for &j in &next[i] {
            depths[j] = bundle_policy::extend_depth(depths[j], depths[i])
                .ok_or("projection depth overflow")?;
            incoming[j] -= 1;
            if incoming[j] == 0 {
                ready.push_back(j);
            }
        }
    }
    if count != rows.len() {
        return Err("Lean truth projection is not topologically ordered.".into());
    }
    Ok(Projection {
        request: format!("{:x}", Sha256::digest(bytes)),
        edges,
        blockers,
        depths,
    })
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
    fn duplicate_edges_longest_path_and_missing_managed_modules() {
        let input = json!([
            {"path":"A","module":"D5.A","imports":["Mathlib","D5.Bad","D5.Bad","Trureturing","D5","D50"]},
            {"path":"B","module":"D5.B","imports":["D5.A","D5.A"]},
            {"path":"C","module":"D5.C","imports":["D5.B","D5.A"]},
            {"path":"D","module":"D5.D","imports":[]}
        ]);
        let result = project(input.to_string().as_bytes()).unwrap();
        assert_eq!(result.depths, [0, 1, 2, 0]);
        assert_eq!(result.edges, BTreeSet::from([(0, 1), (0, 2), (1, 2)]));
        assert_eq!(
            result.blockers,
            vec![
                (0, "D5".into()),
                (0, "D5.Bad".into()),
                (0, "Trureturing".into())
            ]
        );
    }

    #[test]
    fn rejects_cycles_duplicate_paths_aliases_and_missing_imports() {
        for input in [
            json!([{"path":"a","module":"A","imports":["A"]}]),
            json!([{"path":"a","module":"A","imports":["B"]},{"path":"b","module":"B","imports":["A"]}]),
            json!([{"path":"a","module":"A","imports":[]},{"path":"a","module":"B","imports":[]}]),
            json!([{"path":"a","module":"A","imports":[]},{"path":"b","module":"A","imports":[]}]),
            json!([{"path":"a","module":"A"}]),
        ] {
            assert!(project(input.to_string().as_bytes()).is_err());
        }
        assert_eq!(bundle_policy::extend_depth(0, u32::MAX), None);
    }
}
