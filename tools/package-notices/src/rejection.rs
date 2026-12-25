//! Archive smoke tests run the production verifier against disposable copies.
use crate::graph::{FRAMEWORK, LIBRARIES_ERROR, TARGET_ERROR};
use crate::{json::load_manifest, Inventory, DEPS, LOCK};
use anyhow::{ensure, Context, Result};
use serde_json::{json, Value};
use std::{fs, io::Write, path::Path};

const YAML: &str = "THIRD-PARTY-NOTICES/YamlDotNet/LICENSE.txt";
const PACKAGE: &str = "YamlDotNet/18.1.2";
const TRUTH: &str = "Trureturing.Truth/0.1.0";

fn remove(row: &mut Value, key: &str) {
    row.as_object_mut()
        .expect("verified graph object")
        .shift_remove(key);
}

fn rename(row: &mut Value, key: &str, new_key: &str) {
    row[new_key] = row[key].take();
    remove(row, key);
}

pub fn exercise(inventory: &Inventory, source: &Path, assets: &Value) -> Result<()> {
    let temp = tempfile::tempdir()?;
    let root = temp.path();
    for (name, _) in &inventory.files {
        let copy = root.join(name);
        fs::create_dir_all(copy.parent().context("Missing parent.")?)?;
        fs::copy(source.join(name), copy)?;
    }
    inventory.verify(root, assets)?;
    let mut rejected = 0;
    let mut reject = |name: &str, expected: &str| -> Result<()> {
        let error = inventory
            .verify(root, assets)
            .err()
            .with_context(|| format!("Accepted invalid package: {name}"))?;
        ensure!(
            error.to_string() == expected,
            "Expected {expected}, got {error}"
        );
        let path = root.join(name);
        if path.try_exists()? {
            fs::remove_file(&path)?;
        }
        if source.join(name).try_exists()? {
            fs::copy(source.join(name), path)?;
        }
        rejected += 1;
        Ok(())
    };
    fs::remove_file(root.join(YAML))?;
    reject(YAML, &format!("Missing regular file: {YAML}"))?;
    for name in [
        YAML,
        "THIRD-PARTY-NOTICES/QuestPDF/ExternalDependencyLicenses/qpdf.txt",
        "lib/scribe/YamlDotNet.dll",
        "lib/scribe/Scripting/Microsoft.CodeAnalysis.BannedApiAnalyzers.dll",
        "lib/scribe/LatoFont/OFL.txt",
    ] {
        fs::OpenOptions::new()
            .append(true)
            .open(root.join(name))?
            .write_all(b"!")?;
        reject(name, &format!("Content mismatch: {name}"))?;
    }
    let manifest = root.join(DEPS);
    let original = load_manifest(&manifest)?;
    let mut reject_document = |document: Value, reason: &str| -> Result<()> {
        fs::write(&manifest, serde_json::to_vec(&document)?)?;
        reject(DEPS, reason)
    };
    let mut doc = original.clone();
    rename(&mut doc["libraries"], PACKAGE, "YamlDotNet/18.1.3");
    rename(&mut doc["targets"][FRAMEWORK], PACKAGE, "YamlDotNet/18.1.3");
    reject_document(doc, LIBRARIES_ERROR)?;
    let mut doc = original.clone();
    doc["runtimeTarget"]["name"] = json!("unavailable");
    reject_document(doc, TARGET_ERROR)?;

    // Change only the active target, preserving the libraries and every DLL.
    let mut target = |change: fn(&mut Value)| -> Result<()> {
        let mut doc = original.clone();
        change(&mut doc["targets"][FRAMEWORK]);
        reject_document(doc, TARGET_ERROR)
    };
    target(|t| rename(t, PACKAGE, "YamlDotNet/18.1.3"))?;
    target(|t| remove(t, PACKAGE))?;
    target(|t| t["Other/1.0.0"] = json!({}))?;
    target(|t| t["StrataLint.Engine/1.0.0"]["dependencies"]["YamlDotNet"] = json!("18.1.3"))?;
    target(|t| {
        remove(
            &mut t["StrataLint.Scribe/1.0.0"]["dependencies"],
            "QuestPDF",
        )
    })?;
    target(|t| remove(&mut t["Jint/4.4.2"]["dependencies"], "Acornima"))?;
    target(|t| remove(&mut t[PACKAGE]["runtime"], "lib/net10.0/YamlDotNet.dll"))?;
    target(|t| {
        t[PACKAGE]["runtime"]["lib/net10.0/YamlDotNet.dll"]["fileVersion"] = json!("18.1.3.0")
    })?;
    target(|t| {
        t["Microsoft.CodeAnalysis.Common/5.0.0"]["resources"]
            ["lib/net9.0/cs/Microsoft.CodeAnalysis.resources.dll"]["locale"] = json!("fr")
    })?;
    target(|t| {
        t["QuestPDF/2026.7.1"]["runtimeTargets"]["runtimes/linux-arm64/native/libqpdf.so"]["rid"] =
            json!("linux-x64")
    })?;

    for key in [
        TRUTH,
        "StrataLint.Runtime/1.0.0",
        "StrataLint.Engineering/1.0.0",
        "StrataLint.Engine/1.0.0",
        "StrataLint.Scribe/1.0.0",
        PACKAGE,
    ] {
        let mut doc = original.clone();
        remove(&mut doc["libraries"], key);
        reject_document(doc, LIBRARIES_ERROR)?;
    }
    let mut doc = original.clone();
    doc["libraries"]["Extra/1.0.0"] = doc["libraries"][TRUTH].clone();
    reject_document(doc, LIBRARIES_ERROR)?;
    for replacement in ["Other/0.1.0", "Trureturing.Truth/0.1.1"] {
        let mut doc = original.clone();
        rename(&mut doc["libraries"], TRUTH, replacement);
        reject_document(doc, LIBRARIES_ERROR)?;
    }
    for (key, field, value) in [
        (TRUTH, "type", json!("package")),
        (TRUTH, "type", json!("other")),
        (TRUTH, "sha512", json!("unexpected")),
        (PACKAGE, "type", json!("project")),
        (PACKAGE, "sha512", json!("sha512-wrong")),
        (PACKAGE, "path", json!("yamldotnet/18.1.3")),
        (PACKAGE, "hashPath", json!("yamldotnet.18.1.3.nupkg.sha512")),
        (PACKAGE, "serviceable", json!(false)),
    ] {
        let mut doc = original.clone();
        doc["libraries"][key][field] = value;
        reject_document(doc, LIBRARIES_ERROR)?;
    }
    let mut doc = original.clone();
    rename(&mut doc["libraries"], TRUTH, "Trureturing.Truth/0.1.1");
    rename(
        &mut doc["targets"][FRAMEWORK],
        TRUTH,
        "Trureturing.Truth/0.1.1",
    );
    reject_document(doc, LIBRARIES_ERROR)?;
    fs::OpenOptions::new()
        .append(true)
        .open(root.join(LOCK))?
        .write_all(b" ")?;
    reject(LOCK, &format!("Content mismatch: {LOCK}"))?;
    let extra = "lib/scribe/Unlisted.dll";
    fs::write(root.join(extra), b"extra")?;
    reject(extra, &format!("Unaccounted file: {extra}"))?;
    inventory.verify(root, assets)?;
    let mut reordered = original;
    reordered.sort_all_objects();
    fs::write(manifest, serde_json::to_vec(&reordered)?)?;
    inventory.verify(root, assets)?;
    temp.close()?;
    println!(
        "Scribe notices: {rejected} invalid packages rejected. Recovery and reordered JSON passed."
    );
    Ok(())
}
