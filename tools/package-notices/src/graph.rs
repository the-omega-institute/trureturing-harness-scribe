//! Reconstruct both runtime tables without consulting the shipped manifest.
use crate::decision::{self, Graph, Kind};
use crate::json::{canonical, load, object, string};
use crate::{assembly, DEPS, LIB};
use anyhow::{bail, ensure, Context, Result};
use serde_json::{json, Map, Value};
use std::{collections::BTreeMap, path::Path};

pub const FRAMEWORK: &str = ".NETCoreApp,Version=v10.0";
pub const LIBRARIES_ERROR: &str = "Runtime packages differ from the reviewed versions and hashes.";
pub const TARGET_ERROR: &str = "Active runtime target differs from the locked dependency graph.";
pub const RESTORE_ERROR: &str = "Restored runtime packages differ from the reviewed package set.";

pub type Packages = BTreeMap<String, String>;

pub fn basename(path: &str) -> Result<&str> {
    Path::new(path)
        .file_name()
        .and_then(|s| s.to_str())
        .context("Invalid asset path.")
}

struct Runtime<'a> {
    ids: Vec<&'a [u8]>,
    versions: Vec<&'a str>,
    rows: Vec<(&'a str, &'a Value, Kind)>,
}

impl<'a> Runtime<'a> {
    fn select(assets: &'a Value, packages: &Packages) -> Result<Self> {
        let mut runtime = Self {
            ids: vec![],
            versions: vec![],
            rows: vec![],
        };
        let mut keys = Vec::new();
        for (key, row) in object(&assets["targets"]["net10.0"])? {
            let kind = decision::select(
                row.get("runtime").is_some(),
                string(&row["type"])?.as_bytes(),
            );
            match kind {
                Kind::BuildOnly => continue,
                Kind::Package => keys.push(key),
                Kind::Project => (),
                Kind::Invalid => bail!("{RESTORE_ERROR}"),
            }
            let (id, version) = key.split_once('/').context("Invalid runtime key.")?;
            ensure!(
                !version.is_empty() && !id.is_empty() && !runtime.ids.contains(&id.as_bytes()),
                "Invalid or duplicate runtime key: {key}"
            );
            runtime.ids.push(id.as_bytes());
            runtime.versions.push(version);
            runtime.rows.push((key, row, kind));
        }
        keys.sort_unstable();
        ensure!(
            decision::same(
                &serde_json::to_vec(&keys)?,
                &serde_json::to_vec(&packages.keys().collect::<Vec<_>>())?
            ),
            "{RESTORE_ERROR}"
        );
        Ok(runtime)
    }

    // SDK references may contain ranges. Resolve by the selected runtime ID
    // and omit references to build-only analyzers.
    fn edges<'b>(&self, names: impl Iterator<Item = &'b str>) -> Result<Value> {
        let mut edges = Map::new();
        for id in names {
            if let Some(&version) = self
                .versions
                .get(decision::lookup(&self.ids, id.as_bytes()))
            {
                ensure!(
                    edges.insert(id.to_owned(), version.into()).is_none(),
                    "Duplicate dependency: {id}"
                );
            }
        }
        Ok(if edges.is_empty() {
            json!({})
        } else {
            json!({"dependencies":edges})
        })
    }
}

fn library(key: &str, hash: Option<&String>) -> Value {
    if let Some(hash) = hash {
        let path = key.to_ascii_lowercase();
        json!({"type":"package","serviceable":true,"sha512":hash,
            "path":path,"hashPath":format!("{}.nupkg.sha512",path.replace('/',"."))})
    } else {
        json!({"type":"project","serviceable":false,"sha512":""})
    }
}

fn derive(assets: &Value, packages: &Packages, root: &Path) -> Result<(Value, Value)> {
    let runtime = Runtime::select(assets, packages)?;
    let app = &assets["project"];
    let entry_key = format!("StrataLint.Scribe/{}", string(&app["version"])?);
    let direct = object(&app["frameworks"]["net10.0"]["dependencies"])?;
    let projects = object(&app["restore"]["frameworks"]["net10.0"]["projectReferences"])?;
    let refs = projects
        .keys()
        .map(|path| {
            Path::new(path)
                .file_stem()
                .and_then(|s| s.to_str())
                .context("Invalid project reference.")
        })
        .collect::<Result<Vec<_>>>()?;
    let mut entry = runtime.edges(direct.keys().map(String::as_str).chain(refs))?;
    entry["runtime"] = json!({"StrataLint.Scribe.dll":{}});
    let mut targets = json!({});
    let mut libraries = json!({});
    targets[&entry_key] = entry;
    libraries[&entry_key] = library(&entry_key, None);

    for &(key, row, ref kind) in &runtime.rows {
        ensure!(key != entry_key, "Duplicate entry project.");
        let mut node = match row.get("dependencies") {
            Some(deps) => runtime.edges(object(deps)?.keys().map(String::as_str))?,
            None => json!({}),
        };
        let mut assemblies = Map::new();
        for path in object(&row["runtime"])?.keys() {
            let name = basename(path)?;
            let (assembly, file) = assembly::versions(&root.join(LIB).join(name))?;
            let asset = if matches!(kind, Kind::Project) {
                name
            } else {
                path
            };
            let versions = json!({"assemblyVersion":assembly,"fileVersion":file});
            ensure!(
                assemblies.insert(asset.to_owned(), versions).is_none(),
                "Duplicate assembly: {asset}"
            );
        }
        node["runtime"] = assemblies.into();
        if let Some(resources) = row.get("resource") {
            node["resources"] = resources.clone();
        }
        if let Some(native) = row.get("runtimeTargets") {
            let mut files = object(native)?.clone();
            for file in files.values_mut() {
                // SDK convention for non-managed QuestPDF binaries.
                object(file)?;
                file["fileVersion"] = "0.0.0.0".into();
            }
            node["runtimeTargets"] = files.into();
        }
        targets[key] = node;
        libraries[key] = library(key, packages.get(key));
    }
    Ok((libraries, targets))
}

pub fn verify(assets: &Value, packages: &Packages, root: &Path) -> Result<()> {
    let mut document = load(root.join(DEPS))?;
    let (libraries, targets) = derive(assets, packages, root)?;
    let name = document["runtimeTarget"]["name"]
        .as_str()
        .unwrap_or_default()
        .to_owned();
    let shipped = document
        .get_mut("libraries")
        .map(Value::take)
        .unwrap_or_default();
    let active = document
        .get_mut("targets")
        .and_then(|t| t.get_mut(FRAMEWORK))
        .map(Value::take)
        .unwrap_or_default();
    match decision::graph(
        &canonical(libraries)?,
        &canonical(shipped)?,
        name.as_bytes(),
        &canonical(targets)?,
        &canonical(active)?,
    ) {
        Graph::Libraries => bail!("{LIBRARIES_ERROR}"),
        Graph::Target => bail!("{TARGET_ERROR}"),
        Graph::Accepted => Ok(()),
    }
}

#[test]
fn resolves_only_selected_versions_and_requires_the_whole_package_set() -> Result<()> {
    let assets = json!({"targets":{"net10.0":{
        "App/2":{"type":"project","runtime":{}},
        "Pkg/3":{"type":"package","runtime":{}},
        "Tool/1":{"type":"package","build":{}}
    }}});
    let packages = Packages::from([("Pkg/3".into(), "sha512-x".into())]);
    let runtime = Runtime::select(&assets, &packages)?;
    assert_eq!(
        runtime.edges(["Pkg", "Tool", "App"].into_iter())?,
        json!({"dependencies":{"Pkg":"3","App":"2"}})
    );
    assert!(Runtime::select(&assets, &Packages::new()).is_err());
    Ok(())
}
