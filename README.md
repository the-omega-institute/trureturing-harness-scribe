# trureturing Scribe

This repository builds the C# renderer used by `make emit` in trureturing. The host supplies its Blueprint sources, library and frozen state, projection fixtures, and scoped Lean report. Run `trureturing-scribe emit` from the host checkout. `PATHS` selects a NUL-delimited list of changed source paths. The C# workflow asks the host to prepare the scoped Lean report and emits Markdown through the checked report consumer.

The SDK version is in `global.json`. The renderer, its four referenced projects, analyzer resources and NuGet locks come from [trureturing-tools at 5a17078](https://github.com/the-omega-institute/trureturing-tools/tree/5a17078b4607192c1d45da7fd22163f6f5ab818f/tools). The KaTeX distribution includes its own license in `tools/StrataLint.Scribe/Vendor/Katex`.

```sh
dotnet restore tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --locked-mode
dotnet test tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --no-restore -c Release
```

The writer tests use the two projection fixture schemas in `Golden/Projection`. Production reads the selected host's fixtures. See the [Chrono Harness installation guide](.chrono-harness/USAGE.md) for repository maintenance tools.

The C# `resources verify-release --dir DIRECTORY` entry compiles its embedded `verification/resource-manifest.rs` with `rustup run 1.95.0 rustc`. Install the toolchain with `rustup toolchain install 1.95.0 --profile minimal`. The same production Rust function checks both the ZIP and the pack embedded in the DLL. It accepts exactly when the requested and observed lists agree in length, path identity and complete SHA-256, and each identity occurs once. An empty manifest with an empty archive is valid. C# reads the ZIP, resolves the carrier, hashes each resource and checks its document semantics. The Rust adapter interns path names in one shared table and sorts both lists while retaining duplicates. Verus verifies the decision over those observations.

`tools/Truth.Verify` verifies an unpacked Truth release offline against the caller's SHA-256 identity for the exact SHA256SUMS bytes. Restore and build `tools/Truth.Verify/Truth.Verify.csproj` with the locked dependencies, then run `dotnet tools/Truth.Verify/bin/Release/net10.0/Truth.Verify.dll DIRECTORY sha256:HEX`. The managed reader checks both historical and scheduled manifest schemas, file containment, the source revision and the composition of the graph, export and Lean report. The native Rust verifier checks the five manifest file identities and their digests against SHA256SUMS and against the measured artifacts. Raw Lean report validation hashes a stream. The command reports the verified digest and exits 0 on success. Linux CI tests a published bundle and missing, duplicated and changed artifacts.

Run `bin/trureturing-scribe emit`, `bin/trureturing-scribe release`, or `bin/trureturing-scribe filemap [--check]` from the consuming checkout. The filemap command writes the manifest projection to `Generated/FILEMAP.md`. Pass `--check` to compare the existing Markdown bytes. The release command generates and validates the local ZIP and managed carrier under `Generated/scribe-release`.

`bin/trureturing-scribe lean-inputs --paths-from FILE` runs the C# selector in a consumer checkout and writes one dotted Lean module per line. Use `-` to read the path manifest from standard input. Build and restore diagnostics go to stderr. The optional `compiled_project_sources_sha256` in `Meta/ReportProducers/scribe-published-inputs.json` binds the compiler's complete set of Scribe-owned C# source documents. The running assembly reads its embedded portable PDB. For each project-relative repository path, ordered ordinally, the digest covers its UTF-8 path, a NUL byte, its lowercase SHA-256 in ASCII, and a newline. The required Scribe source glob accepts those authenticated paths and still selects matching host changes. SDK admission reads the fork’s architecture rules when that directory is present and otherwise uses the three rule files shipped with the renderer.

`lean-inputs --affected --paths-from FILE --base SHA` accepts a name-only comparison. When the aggregate pin, its cached archive, and all effective `tools/` entries are absent from the current snapshot, a matching Scribe release inventory supplies the historical virtual paths. The base still has to contain the aggregate pin with no tracked `tools/` entries. The archive comparator reads and checks the complete cached base archive whenever one exists. Non-tools paths from the comparison continue into Lean selection.

For the two enrolled Inspector handoffs, `--affected` can omit synthetic archive removals from import traversal. Explicit tool changes and changed registration files prevent reuse. The planner sends the helper one pair of bytes per authenticated module, recording membership in the expanded changes and presence in the effective sources. Verus checks that the native decision requires both facts for each of the 143 modules, the exact frame length, a matching archive and registration, and no overlay. Path enumeration, lookups, hashing, filesystem checks and transport supply trusted observations. A negative verdict retains normal import traversal. Projection still receives all semantic changes.

Both `--affected` and `--projection-affected` authenticate the registered Lean runtime before reading its managed assembly. The packaged planner helper compares the registered and observed provenance digests. After strict JSON decoding, the same helper requires the exact Lean project and original Tools source URL, a nonblank SDK and 40 lowercase hexadecimal revision characters. The URL identifies the producer and is never fetched. Verus checks these decisions on decoded fields. File reads, hashing, decoding, transport, process status and subsequent assembly and symbol checks are outside that proof. An unavailable helper fails the registered check with exit 2. Ordinary path selection does not need the helper.

For a Linux x86-64 source checkout, build the helper before building the planner. Use the matching `linux-aarch64` or `macos-aarch64` suffix on ARM64.

```sh
mkdir -p libexec
rustup run 1.95.0 rustc --edition=2021 -O -C strip=symbols verification/tools-release-members.rs -o libexec/tools-release-members-linux-x86_64
```

The Scribe Markdown workflow packages the universal archive on manual dispatch. The package includes the inventory executables for Linux x86-64, Linux ARM64, and macOS ARM64 and uses the consumer's existing .NET entry point. To add a release, run the built Scribe DLL with `resources tools-release-inventory --archive FILE --sha256 DIGEST` and append its output to `verification/tools-release-members.tsv` separated by a blank line. The generator authenticates the archive with the complete SHA-256 and uses the same member reader as historical replay. Each enrolled inventory includes the root license at `tools/LICENSE`.

| Aggregate tools release | Source commit | Archive members |
| --- | --- | ---: |
| #184 | `9ffed006c613a295f6e1096c5b50baeff69e58cf` | 1,465 |
| #189 | `863f29a4ec14d837ceb721fdf7470062485dc874` | 1,464 |
| #190 | `768e0e0336ed176f6da82e046610ff07e4f45819` | 1,460 |

Admission supplies its decoded repository snapshot to `lean-inputs --projection-affected --snapshot-from -`. The JSON object contains `changes` (repository paths, including deleted files) and `files` (observed paths mapped to base64 contents or null). Include the bytes of `lean-report-inputs.json`, `Meta/engineering-projects.json` and the files under `Meta/ReportProducers/`. The renderer applies the same producer registration as the affected planner and writes `true` or `false`. Invalid input or an unavailable registered component exits 2.

The `actions/admit-truth-publication` action checks the downloaded record before the host uses its publishing credentials. The build's offline verifier supplies the SHA-256 of that exact record. The workflow supplies the report source commit and producer pin independently. The production Rust decision also consumes the protected-dev, repository and workflow-run observations. For a workflow completion event it requires success in the same repository. Scheduled and manual runs use the existing protected-branch conditions. An ineligible record exits 1. Invalid arguments exit 2.

The Rust `trureturing-truth-export` command generates the canonical V2 export from the frozen state at the selected commit, the graph's closed nodes/managed edges, and the validated raw Lean report. The issuer supplies these immutable observations before graph annotation and bundle assembly. The exporter computes each module statement ID, dependency-addressed frozen ID, axiom set and declaration annotations. The managed bundle reader checks the result with the shared wire contract. The pinned SDK supplies the relaxed JSON encoder's BMP table. The Rust writer uses it alongside ordinal UTF-16 ordering. CI compares the complete export with the released 20,834-node historical artifact.

Verus checks the declaration marker emitted by the Rust exporter. It is present exactly when the measured axiom list is empty, the library list is nonempty and every library name is `OmegaInit` or `OmegaMath`. These annotations are used only for the matching frozen module statement. File decoding, the SHA-256 implementation and graph topology are inputs to the native computation.
