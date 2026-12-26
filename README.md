# trureturing Scribe

This repository builds the C# renderer used by `make emit` in trureturing. The host supplies its Blueprint sources, library and frozen state, projection fixtures, and scoped Lean report. Run `trureturing-scribe emit` from the host checkout. `PATHS` selects a NUL-delimited list of changed source paths. The C# workflow asks the host to prepare the scoped Lean report and emits Markdown through the checked report consumer.

The SDK version is in `global.json`. The renderer, its four referenced projects, analyzer resources and NuGet locks come from [trureturing-tools at 5a17078](https://github.com/the-omega-institute/trureturing-tools/tree/5a17078b4607192c1d45da7fd22163f6f5ab818f/tools). The KaTeX distribution includes its own license in `tools/StrataLint.Scribe/Vendor/Katex`.

```sh
dotnet restore tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --locked-mode
dotnet test tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --no-restore -c Release
```

The writer tests use the two projection fixture schemas in `Golden/Projection`. Production reads the selected host's fixtures. See the [Chrono Harness installation guide](.chrono-harness/USAGE.md) for repository maintenance tools.

The installed content command and the Scribe DLL accept `content-check --scoped [--report FILE] --targets-from FILE --paths-from FILE`. The two manifests are NUL-delimited. Use `-` for stdin. Supply a Report for nonempty targets. Empty targets require an omitted Report and a successful selection of zero definitions.

Build the native input decision on each target platform before building a scoped content installation. The project copies the supplied libraries from `libexec` beside the DLL. The command loads only the library for its .NET runtime identifier. A missing or incompatible library stops scoped admission with exit 2. Other commands do not load it.

```sh
project=tools/StrataLint.Scribe/StrataLint.Scribe.csproj
rid=$(dotnet msbuild "$project" -getProperty:NETCoreSdkRuntimeIdentifier)
mkdir -p libexec
rustup run 1.95.0 rustc --edition=2021 --crate-type=cdylib -C opt-level=2 -C strip=symbols \
  verification/scoped_report.rs -o "libexec/scribe-scoped-report-$rid"
dotnet restore "$project" --locked-mode
dotnet build "$project" --no-restore -c Release
```

Verify the exported function with `verus --no-cheating --no-external-by-default --edition=2021 --crate-type=lib verification/scoped_report.rs`. Its contract relates all seven return codes to the parsed target count, Report presence and selector observations. The content archive must supply the paired native library. A library with the right export can return incorrect decisions, so authenticate the whole archive before installation. Argument parsing, library loading, marshalling, file reads, selector results and dispatch to the existing readers remain trusted. Report authentication and document checks run separately.

The [scoped Report workflow](.github/workflows/scoped-report.yml) verifies the Rust source and runs its tests. It collects native builds for `linux-x64`, `linux-arm64` and `osx-arm64` in a single candidate source archive. Each runner checks the archive digest and installs the same bytes. The test assembly uses the DLL and library copied by the installed project. The C# checks exercise the ABI, scoped command, withdrawal, missing export and recovery. The workflow also rebuilds over a damaged output with matching length and timestamp.

The host selects the `scribe-content` archive through `Meta/scribe-content/mise.toml`. A source-only archive cannot supply the scoped decision. Keep the launcher and the registered Inspector reader with this component. The dependency snapshot command runs independently of the library. Roll back by selecting the previous authenticated component as a unit. The workflow restores the candidate library locally. Host adoption and rollback require separate verification.

The C# `resources verify-release --dir DIRECTORY` entry compiles its embedded `verification/resource-manifest.rs` with `rustup run 1.95.0 rustc`. Install the toolchain with `rustup toolchain install 1.95.0 --profile minimal`. The same production Rust function checks both the ZIP and the pack embedded in the DLL. It accepts exactly when the requested and observed lists agree in length, path identity and complete SHA-256, and each identity occurs once. An empty manifest with an empty archive is valid. C# reads the ZIP, resolves the carrier, hashes each resource and checks its document semantics. The Rust adapter interns path names in one shared table and sorts both lists while retaining duplicates. Verus verifies the decision over those observations.

`tools/Truth.Verify` verifies an unpacked Truth release offline against the caller's SHA-256 identity for the exact SHA256SUMS bytes. Restore and build `tools/Truth.Verify/Truth.Verify.csproj` with the locked dependencies, then run `dotnet tools/Truth.Verify/bin/Release/net10.0/Truth.Verify.dll DIRECTORY sha256:HEX`. The managed reader checks both historical and scheduled manifest schemas, file containment, the source revision and the composition of the graph, export and Lean report. The native Rust verifier checks the five manifest file identities and their digests against SHA256SUMS and against the measured artifacts. Raw Lean report validation hashes a stream. The command reports the verified digest and exits 0 on success. Linux CI tests a published bundle and missing, duplicated and changed artifacts.

Run `bin/trureturing-scribe emit`, `bin/trureturing-scribe release`, or `bin/trureturing-scribe filemap [--check]` from the consuming checkout. The filemap command writes the manifest projection to `Generated/FILEMAP.md`. Pass `--check` to compare the existing Markdown bytes. The release command generates and validates the local ZIP and managed carrier under `Generated/scribe-release`.

`bin/trureturing-scribe lean-inputs --paths-from FILE` runs the C# selector in a consumer checkout and writes one dotted Lean module per line. Use `-` to read the path manifest from standard input. Build and restore diagnostics go to stderr. The optional `compiled_project_sources_sha256` in `Meta/ReportProducers/scribe-published-inputs.json` binds the compiler's complete set of Scribe-owned C# source documents. The running assembly reads its embedded portable PDB. For each project-relative repository path, ordered ordinally, the digest covers its UTF-8 path, a NUL byte, its lowercase SHA-256 in ASCII, and a newline. The required Scribe source glob accepts those authenticated paths and still selects matching host changes. SDK admission reads the fork’s architecture rules when that directory is present and otherwise uses the three rule files shipped with the renderer.

Admission supplies its decoded repository snapshot to `lean-inputs --projection-affected --snapshot-from -`. The JSON object contains `changes` (repository paths, including deleted files) and `files` (observed paths mapped to base64 contents or null). Include the bytes of `lean-report-inputs.json`, `Meta/engineering-projects.json` and the files under `Meta/ReportProducers/`. The renderer applies the same producer registration as the affected planner and writes `true` or `false`. Invalid input or an unavailable registered component exits 2.

The `actions/admit-truth-publication` action checks the downloaded record before the host uses its publishing credentials. The build's offline verifier supplies the SHA-256 of that exact record. The workflow supplies the report source commit and producer pin independently. The production Rust decision also consumes the protected-dev, repository and workflow-run observations. For a workflow completion event it requires success in the same repository. Scheduled and manual runs use the existing protected-branch conditions. An ineligible record exits 1. Invalid arguments exit 2.

The Rust `trureturing-truth-export` command generates the canonical V2 export from the frozen state at the selected commit, the graph's closed nodes/managed edges, and the validated raw Lean report. The issuer supplies these immutable observations before graph annotation and bundle assembly. The exporter computes each module statement ID, dependency-addressed frozen ID, axiom set and declaration annotations. The managed bundle reader checks the result with the shared wire contract. The pinned SDK supplies the relaxed JSON encoder's BMP table. The Rust writer uses it alongside ordinal UTF-16 ordering. CI compares the complete export with the released 20,834-node historical artifact.

Verus checks the declaration marker emitted by the Rust exporter. It is present exactly when the measured axiom list is empty, the library list is nonempty and every library name is `OmegaInit` or `OmegaMath`. These annotations are used only for the matching frozen module statement. File decoding, the SHA-256 implementation and graph topology are inputs to the native computation.
