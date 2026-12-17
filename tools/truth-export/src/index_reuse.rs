use crate::{bundle_policy, Result};
use serde::Serialize;
use std::collections::BTreeSet;
use std::io::{Read, Write};

#[derive(Serialize, Debug, PartialEq)]
struct Plan<'a> {
    mode: &'static str,
    affected: BTreeSet<&'a str>,
}

// Mirror FileMapDocuments.IsPolicyPath including dotted sibling fragments.
fn filemap(path: &str) -> bool {
    path == "Meta/FILEMAP.toml"
        || path
            .strip_prefix("Meta/FILEMAP.")
            .and_then(|name| name.strip_suffix(".toml"))
            .is_some_and(|name| {
                name.split('.').all(|part| {
                    let mut chars = part.bytes();
                    chars.next().is_some_and(|c| c.is_ascii_lowercase())
                        && chars.all(|c| c.is_ascii_lowercase() || c.is_ascii_digit())
                })
            })
}

fn plan<'a>(paths: impl IntoIterator<Item = &'a str>) -> Plan<'a> {
    let mut affected = BTreeSet::new();
    let mut policy = false;
    for path in paths {
        policy |= filemap(path);
        if let Some(gid) = path.strip_prefix("Blueprint/").and_then(|name| {
            name.strip_suffix(".scribe.cs")
                .or_else(|| name.strip_suffix(".md"))
        }) {
            affected.insert(gid);
        }
    }
    let mode = match bundle_policy::index_reuse(policy, affected.len()) {
        0 => {
            affected.clear();
            "rebuild"
        }
        1 => "reuse",
        2 => "entries",
        _ => unreachable!(),
    };
    Plan { mode, affected }
}

pub fn write(input: impl Read, output: impl Write) -> Result<()> {
    let paths: Vec<String> = serde_json::from_reader(input)?;
    serde_json::to_writer(output, &plan(paths.iter().map(String::as_str)))?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn policy_changes_override_projection_only_reuse() {
        for path in ["Meta/FILEMAP.toml", "Meta/FILEMAP.docs.reports2.toml"] {
            assert_eq!(
                plan(["Blueprint/A.md", path]),
                Plan {
                    mode: "rebuild",
                    affected: BTreeSet::new()
                }
            );
        }
        assert_eq!(
            plan([
                "Meta/FILEMAP.Docs.toml",
                "Meta/FILEMAP.0.toml",
                "Meta/FILEMAP.a..b.toml",
                "docs/A.md",
                "Blueprint/F.cs"
            ])
            .mode,
            "reuse"
        );
    }

    #[test]
    fn a_pair_is_refreshed_once_when_either_member_changed() {
        let selected = plan([
            "Blueprint/A.md",
            "Blueprint/A.scribe.cs",
            "Blueprint/D5/B.scribe.cs",
            "Blueprint/C.md",
        ]);
        assert_eq!(selected.mode, "entries");
        assert_eq!(selected.affected, BTreeSet::from(["A", "D5/B", "C"]));
    }
}
