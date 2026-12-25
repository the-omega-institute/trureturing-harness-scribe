//! The build-time fetch package verifier. Run from the locked SDK checkout.
#![forbid(unsafe_code)]

mod assembly;
mod decision;
mod graph;
mod json;
mod nuget;
mod pins;
mod rejection;

use anyhow::{bail, ensure, Context, Result};
use decision::FileRow;
use serde_json::Value;
use sha2::{Digest, Sha256};
use std::fs::{self, File};
use std::io::{self, Read, Write};
use std::path::{Component, Path};
use std::process::ExitCode;

const NOTICES: &str = "THIRD-PARTY-NOTICES";
const LOCK: &str = "tools/StrataLint.Scribe/packages.lock.json";
const LIB: &str = "lib/scribe";
const DEPS: &str = "lib/scribe/StrataLint.Scribe.deps.json";

fn digest(mut input: impl Read) -> Result<String> {
    let mut hash = Sha256::new();
    io::copy(&mut input, &mut hash)?;
    Ok(format!("{:x}", hash.finalize()))
}

fn hash_file(path: &Path) -> Result<String> {
    digest(File::open(path).with_context(|| format!("Cannot open {}", path.display()))?)
}

// Check each component before reading or creating descendants. Packaging runs
// in a private, quiescent directory, with no concurrent writer.
fn regular(root: &Path, name: &str, create_parents: bool) -> Result<bool> {
    let mut path = root.to_owned();
    let mut components = Path::new(name).components().peekable();
    ensure!(root.symlink_metadata()?.is_dir(), "Invalid package root.");
    while let Some(component) = components.next() {
        ensure!(
            matches!(component, Component::Normal(_)),
            "Invalid package path: {name}"
        );
        path.push(component);
        let leaf = components.peek().is_none();
        match path.symlink_metadata() {
            Ok(info) if leaf => return Ok(info.is_file()),
            Ok(info) if !info.is_dir() => return Ok(false),
            Ok(_) => (),
            Err(e) if e.kind() == io::ErrorKind::NotFound => {
                if !create_parents {
                    return Ok(false);
                }
                if leaf {
                    return Ok(true);
                }
                fs::create_dir(&path)?;
            }
            Err(e) => return Err(e.into()),
        }
    }
    Ok(false)
}

#[derive(Default)]
struct Inventory {
    files: Vec<(String, Option<String>)>,
    notices: Vec<(String, Vec<u8>)>,
    packages: graph::Packages,
}

impl Inventory {
    fn add(&mut self, name: String, pin: Option<String>) -> Result<()> {
        ensure!(
            Path::new(&name)
                .components()
                .all(|c| matches!(c, Component::Normal(_))),
            "Invalid package path: {name}"
        );
        ensure!(
            !self.files.iter().any(|(p, _)| *p == name),
            "Duplicate package path: {name}"
        );
        self.files.push((name, pin));
        Ok(())
    }

    fn notice(&mut self, name: &str, bytes: Vec<u8>) -> Result<()> {
        ensure!(!bytes.is_empty(), "Empty notice: {name}");
        let path = format!("{NOTICES}/{name}");
        self.add(path.clone(), Some(digest(bytes.as_slice())?))?;
        self.notices.push((path, bytes));
        Ok(())
    }

    fn build(assets: &Value, rust_docs: &Path) -> Result<Self> {
        let mut inventory = Self::default();
        for &(name, hash) in pins::SOURCES {
            inventory.add(name.into(), Some(hash.into()))?;
        }
        inventory.add(LOCK.into(), Some(hash_file(Path::new(LOCK))?))?;
        nuget::collect(&mut inventory, assets, rust_docs)?;

        for assembly in [
            "StrataLint.Engine",
            "StrataLint.Engineering",
            "StrataLint.Runtime",
            "StrataLint.Scribe",
            "Trureturing.Truth",
        ] {
            for ext in ["dll", "pdb"] {
                inventory.add(format!("{LIB}/{assembly}.{ext}"), None)?;
            }
        }
        inventory.add("libexec/resource-fetch".into(), None)?;
        inventory.add(DEPS.into(), None)?;
        inventory.add(format!("{LIB}/StrataLint.Scribe.runtimeconfig.json"), None)?;
        let architecture = Path::new("tools/Architecture");
        let mut names = Vec::new();
        for item in fs::read_dir(architecture)? {
            let name = item?
                .file_name()
                .into_string()
                .map_err(|_| anyhow::anyhow!("Invalid architecture filename."))?;
            if name.starts_with("BannedSymbols") && name.ends_with(".txt") {
                names.push(name);
            }
        }
        names.sort();
        names.push("ScribeScriptAllowlist.txt".into());
        for name in names {
            inventory.add(
                format!("{LIB}/Scripting/{name}"),
                Some(hash_file(&architecture.join(&name))?),
            )?;
        }
        Ok(inventory)
    }

    fn stage(&self, root: &Path) -> Result<()> {
        for (name, bytes) in &self.notices {
            ensure!(regular(root, name, true)?, "Missing regular file: {name}");
            let destination = root.join(name);
            let parent = destination.parent().context("Missing notice directory.")?;
            // Replace the leaf only after writing the complete notice. This
            // also prevents an existing hard link from redirecting writes.
            let mut temp = tempfile::Builder::new()
                .permissions({
                    use std::os::unix::fs::PermissionsExt;
                    fs::Permissions::from_mode(0o666)
                })
                .tempfile_in(parent)?;
            temp.write_all(bytes)?;
            temp.persist(destination)?;
        }
        Ok(())
    }

    fn verify(&self, root: &Path, assets: &Value) -> Result<()> {
        let mut observations = Vec::new();
        // A read error ends the observable prefix. Resolve any earlier
        // missing file or digest mismatch before reporting that error.
        let acquired = self.files.iter().try_for_each(|(name, pin)| -> Result<()> {
            let present = regular(root, name, false)?;
            let hash = if present && pin.is_some() {
                hash_file(&root.join(name))?
            } else {
                String::new()
            };
            observations.push((present, hash));
            Ok(())
        });
        let rows: Vec<_> = self
            .files
            .iter()
            .zip(&observations)
            .map(|((_, pin), (present, hash))| FileRow {
                regular: *present,
                pin: pin.as_deref().map(str::as_bytes),
                observed: hash.as_bytes(),
            })
            .collect();
        let first = decision::first_error(&rows);
        if let Some(row) = rows.get(first) {
            let name = &self.files[first].0;
            if !row.regular {
                bail!("Missing regular file: {name}");
            }
            bail!("Content mismatch: {name}");
        }
        acquired?;
        let names: Vec<_> = self.files.iter().map(|(name, _)| name.as_bytes()).collect();
        for folder in ["lib", "libexec", NOTICES] {
            reject_extras(root, folder, &names)?;
        }
        graph::verify(assets, &self.packages, root)
    }
}

fn reject_extras(root: &Path, folder: &str, expected: &[&[u8]]) -> Result<()> {
    // Directory.EnumerateFiles queues subdirectories in enumeration order.
    let mut pending = std::collections::VecDeque::from([folder.to_owned()]);
    while let Some(folder) = pending.pop_front() {
        for entry in fs::read_dir(root.join(&folder))? {
            let entry = entry?;
            let file = entry.file_name();
            let name = format!(
                "{folder}/{}",
                file.to_str().context("Invalid package filename.")?
            );
            if entry.file_type()?.is_dir() {
                pending.push_back(name);
            } else if decision::lookup(expected, name.as_bytes()) == expected.len() {
                bail!("Unaccounted file: {name}");
            }
        }
    }
    Ok(())
}

fn run(mode: &str, root: &Path, docs: &Path) -> Result<()> {
    let assets = json::load("tools/StrataLint.Scribe/obj/project.assets.json")?;
    let inventory = Inventory::build(&assets, docs)?;
    if mode == "stage" {
        inventory.stage(root)?;
    }
    inventory.verify(root, &assets)?;
    if mode == "test" {
        rejection::exercise(&inventory, root, &assets)?;
    }
    let count = inventory
        .files
        .iter()
        .filter(|(name, _)| name.starts_with("lib/scribe/"))
        .count();
    println!(
        "Scribe notices: {} NuGet packages, {count} published files verified.",
        pins::PACKAGES.len()
    );
    Ok(())
}

fn main() -> ExitCode {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    if let [mode, root, docs] = args.as_slice() {
        if let Some(mode @ ("stage" | "check" | "test")) = mode.to_str() {
            return match run(mode, Path::new(root), Path::new(docs)) {
                Ok(()) => ExitCode::SUCCESS,
                Err(err) => {
                    eprintln!("Scribe notices: {err}");
                    ExitCode::FAILURE
                }
            };
        }
    }
    eprintln!("usage: package-notices stage|check|test PACKAGE_ROOT RUST_DOCS");
    ExitCode::from(2)
}

#[cfg(test)]
mod tests;
