use crate::graph::basename;
use crate::json::{load, object, string};
use crate::{decision, digest, pins, Inventory, LIB, LOCK};
use anyhow::{ensure, Context, Result};
use roxmltree::Document;
use serde_json::Value;
use std::fmt::Write;
use std::fs::{self, File};
use std::io::{Read, Seek};
use std::path::Path;
use zip::ZipArchive;

fn index_entry(
    zip: &mut ZipArchive<File>,
    key: &str,
    id: &str,
    directory: &str,
    index: &mut String,
) -> Result<()> {
    let mut xml = String::new();
    zip.by_name(&format!("{id}.nuspec"))?
        .read_to_string(&mut xml)?;
    let spec = Document::parse(&xml)?;
    let meta = spec
        .root_element()
        .children()
        .find(|n| n.tag_name().name() == "metadata")
        .context("Missing nuspec metadata.")?;
    let field = |name: &str| meta.children().find(|n| n.tag_name().name() == name);
    let repo = field("repository").context("Missing repository.")?;
    let url = repo.attribute("url").context("Missing repository URL.")?;
    let commit = repo
        .attribute("commit")
        .context("Missing repository commit.")?;
    let license = field("license")
        .and_then(|n| n.text())
        .context("Missing license.")?;
    let credit = field("copyright")
        .or_else(|| field("authors"))
        .and_then(|n| n.text())
        .context("Missing attribution.")?;
    writeln!(index,"* [{key}](https://www.nuget.org/packages/{key}) [source]({url}/tree/{commit}) [{license}]({directory}/) — {credit}")?;
    Ok(())
}

fn payload(
    output: &mut Inventory,
    zip: &mut ZipArchive<File>,
    source: &str,
    destination: &str,
) -> Result<()> {
    let input = zip
        .by_name(source)
        .with_context(|| format!("Missing NuGet asset: {source}"))?;
    output.add(format!("{LIB}/{destination}"), Some(digest(input)?))
}

fn collect_package(
    output: &mut Inventory,
    mut zip: ZipArchive<File>,
    id: &str,
    directory: &str,
    assets: &Value,
) -> Result<()> {
    object(assets)?;
    for group in ["runtime", "resource", "runtimeTargets"] {
        if let Some(files) = assets.get(group) {
            for (path, row) in object(files)? {
                let destination = match group {
                    "resource" => format!("{}/{}", string(&row["locale"])?, basename(path)?),
                    "runtimeTargets" => path.to_owned(),
                    _ => basename(path)?.to_owned(),
                };
                payload(output, &mut zip, path, &destination)?;
            }
        }
    }
    if decision::analyzer(id.as_bytes()) {
        for name in [
            "Microsoft.CodeAnalysis.BannedApiAnalyzers.dll",
            "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll",
        ] {
            payload(
                output,
                &mut zip,
                &format!("analyzers/dotnet/cs/{name}"),
                &format!("Scripting/{name}"),
            )?;
        }
    }

    let names = zip
        .file_names()
        .map(|n| n.map(|s| s.into_owned()))
        .collect::<Result<Vec<_>, _>>()?;
    for name in names {
        let extra = decision::extras(name.as_bytes());
        if extra.font {
            payload(output, &mut zip, &name, &name)?;
        }
        if extra.notice {
            let dest = if extra.qualified {
                format!("{id}/{name}")
            } else {
                name.replace("//", "/")
            };
            let mut bytes = Vec::new();
            zip.by_name(&name)?.read_to_end(&mut bytes)?;
            output.notice(&format!("{directory}/{dest}"), bytes)?;
        }
    }
    Ok(())
}

pub fn collect(output: &mut Inventory, assets: &Value, docs: &Path) -> Result<()> {
    let folders = object(&assets["packageFolders"])?;
    ensure!(folders.len() == 1, "Expected one NuGet package folder.");
    let cache = Path::new(folders.keys().next().context("Missing package folder.")?);
    let lock = load(LOCK)?;
    let mut index =
        String::from("# Third-party notices\n\nNuGet packages distributed with Scribe fetch\n\n");
    for &(key, pin) in pins::PACKAGES {
        let (id, version) = key.split_once('/').context("Invalid package pin.")?;
        let locked = &lock["dependencies"]["net10.0"][id];
        let hash = string(&locked["contentHash"])?;
        ensure!(
            decision::lock_matches(
                version.as_bytes(),
                string(&locked["resolved"])?.as_bytes(),
                hash.as_bytes(),
                string(&assets["libraries"][key]["sha512"])?.as_bytes()
            ),
            "Lock/restore mismatch: {key}"
        );
        if !decision::analyzer(id.as_bytes()) {
            output.packages.insert(key.into(), format!("sha512-{hash}"));
        }
        let folder = key.to_ascii_lowercase();
        let archive = cache
            .join(&folder)
            .join(format!("{}.nupkg", folder.replace('/', ".")));
        let mut file =
            File::open(&archive).with_context(|| format!("Cannot open {}", archive.display()))?;
        ensure!(
            decision::same(pin.as_bytes(), digest(&mut file)?.as_bytes()),
            "Unexpected NuGet archive: {key}"
        );
        file.rewind()?;
        let mut zip = ZipArchive::new(file)?;
        let directory = if id.starts_with("Microsoft.CodeAnalysis.") {
            "Roslyn"
        } else {
            id
        };
        index_entry(&mut zip, key, id, directory, &mut index)?;
        collect_package(
            output,
            zip,
            id,
            directory,
            &assets["targets"]["net10.0"][key],
        )?;
    }

    for name in [
        "COPYRIGHT-library.html",
        "licenses/MIT.txt",
        "licenses/Apache-2.0.txt",
    ] {
        output.notice(
            &format!("Rust/{name}"),
            fs::read(docs.join(name))
                .with_context(|| format!("Cannot read Rust notice: {name}"))?,
        )?;
    }
    index.push_str("\n[KaTeX 0.16.22](../tools/StrataLint.Scribe/Vendor/Katex/LICENSE) is embedded in Scribe.\n\
        [Lato fonts](../lib/scribe/LatoFont/OFL.txt) ship with QuestPDF.\n\
        [Rust standard library 1.95.0](Rust/COPYRIGHT-library.html) is linked into resource-fetch.\n");
    output.notice("README.md", index.into_bytes())
}
