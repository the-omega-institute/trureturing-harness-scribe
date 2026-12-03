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

Run `bin/trureturing-scribe emit`, `bin/trureturing-scribe release`, or `bin/trureturing-scribe filemap [--check]` from the consuming checkout. The filemap command writes the manifest projection to `Generated/FILEMAP.md`. Pass `--check` to compare the existing Markdown bytes. Pass `--generated-artifacts` to print the ordinally sorted JSON array of generated paths, producers and artifact IDs from the current checkout. The release command generates and validates the local ZIP and managed carrier under `Generated/scribe-release`.

Run `bin/trureturing-scribe filemap --actor-bindings` to read the compiled implementation types for the FILEMAP roles `ScribeEmitter` and `ScribeCompiler`. The command writes a JSON object and works without a project checkout.

Run `bin/trureturing-scribe filemap --release-actor-binding` from any working directory. It writes `{"ScribeReleaseCommands":"StrataLint.Scribe.ScribeReleaseCommands"}` to stdout and sends build diagnostics to stderr. The FILEMAP consumer can use this binding for `produced_by`, `consumed_by`, and `verified_by` under `Generated/scribe-release/**` only.

Run `bin/trureturing-scribe filemap --sdk-actor-binding` to read the compiled types of `ScribeSdkAdmission` and `ScribeSdkBatch`. The former starts the SDK and evaluates its diagnostics. The latter creates the temporary projects under `build/scribe-sdk/`, reads their SARIF logs, and removes the batch directory.

Run `bin/trureturing-scribe filemap --report-producer-binding` to identify the running statement projection planner, its producer scope and its reader of published input checksums. These implementations read the two Scribe declarations under `Meta/ReportProducers/`.

`bin/trureturing-scribe lean-inputs --paths-from FILE` runs the C# selector in a consumer checkout and writes one dotted Lean module per line. Use `-` to read the path manifest from standard input. Build and restore diagnostics go to stderr. SDK admission reads the fork’s architecture rules when that directory is present and otherwise uses the three rule files shipped with the renderer.

The `actions/admit-truth-publication` action checks the downloaded record before the host uses its publishing credentials. The build's offline verifier supplies the SHA-256 of that exact record. The workflow supplies the report source commit and producer pin independently. The production Rust decision also consumes the protected-dev, repository and workflow-run observations. For a workflow completion event it requires success in the same repository. Scheduled and manual runs use the existing protected-branch conditions. An ineligible record exits 1. Invalid arguments exit 2.

The Rust `trureturing-truth-export` command generates the canonical V2 export from the frozen state at the selected commit, the graph's closed nodes/managed edges, and the validated raw Lean report. The issuer supplies these immutable observations before graph annotation and bundle assembly. The exporter computes each module statement ID, dependency-addressed frozen ID, axiom set and declaration annotations. The managed bundle reader checks the result with the shared wire contract. The pinned SDK supplies the relaxed JSON encoder's BMP table. The Rust writer uses it alongside ordinal UTF-16 ordering. CI compares the complete export with the released 20,834-node historical artifact.

Verus checks the declaration marker emitted by the Rust exporter. It is present exactly when the measured axiom list is empty, the library list is nonempty and every library name is `OmegaInit` or `OmegaMath`. These annotations are used only for the matching frozen module statement. File decoding, the SHA-256 implementation and graph topology are inputs to the native computation.
