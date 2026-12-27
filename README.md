# Scribe content checks

The host selects this component through `Meta/scribe-content/mise.toml`. Run the installed command in the host Git checkout. For a scoped Report both plan readers supply `TRURETURING_ADMISSION`, the absolute path of the selected Admission executable. Its installation supplies the Rust library `managed/trureturing-engineering`. Missing or incompatible providers stop the scoped check with exit 2. The Inspector query requires neither this variable nor the library.

```sh
trureturing-scribe content-check --scoped --report report.json --targets-from roots --paths-from documents
trureturing-scribe content-check --dependency-sources --snapshot-from - < snapshot.json
```

The batch reader writes NUL-delimited files with Lean source paths and changed document paths. Each batch has at least one target and a scoped Report with its companion materials. An empty plan schedules no command. The reader checks source and selected fact bindings, frozen state, proof findings, document freshness, Describe and Markdown formulas. It compares rendered bytes in memory. It never updates the host documents. Exit 0 means the selected checks passed, 1 identifies content failures and 2 identifies an invalid request or unavailable input.

The dependency query reads a JSON snapshot with base64 file values for `lean-report-inputs.json`, `Meta/ReportProducers/inspector-planning-sources.json` and `.config/mise/conf.d/compiled-judge-runtime.toml`. It verifies the registered Inspector modules in the selected runtime and writes their paths and base64 bytes as a JSON object on stdout. This query runs independently of Report admission.

## Installation and verification

Authenticate the archive before installation. It contains the launcher, locked SDK projects, analyzer inputs, licenses and a native decision library for each supported runtime. The launcher builds the typed reader with the SDK selected by `global.json`. The host supplies its own Blueprint, Library, Problems, projection fixtures and Lean sources. The content workflow checks the installed library against its build, exercises a nonempty batch and rejects a stale source and a missing library before testing recovery.

Build the matching native library and consumer from a checkout with the selected SDK and Rust 1.95.0.

```sh
project=tools/StrataLint.Scribe/StrataLint.Scribe.csproj
rid=$(dotnet msbuild "$project" -getProperty:NETCoreSdkRuntimeIdentifier)
mkdir -p libexec
rustc --edition=2021 --crate-type=cdylib -C opt-level=2 -C strip=symbols \
  verification/scoped_report.rs -o "libexec/scribe-scoped-report-$rid"
dotnet restore "$project" --locked-mode
dotnet build "$project" --no-restore -c Release
verus --no-cheating --no-external-by-default --edition=2021 --crate-type=lib verification/scoped_report.rs
```

Rust decides whether a batch can enter the reader and checks each module's path, source hash and selected protected digest. The batch uses the [Admission proof rules](https://github.com/the-omega-institute/trureturing-harness-ci/blob/535149eb4cebfbe8c0e74d8b1f7fc3bd356bcc2f/ci-detect/src/lean_closure/findings.rs) on the bound rows before document work. Rust selects the batch's axiom owner and requests SL-002 before SL-020. Frozen-state findings precede both. The [provider proofs](https://github.com/the-omega-institute/trureturing-harness-ci/blob/535149eb4cebfbe8c0e74d8b1f7fc3bd356bcc2f/ci-detect/src/lean_closure_policy.rs) cover the frontier exception, membership decision and finding order on supplied observations. The host authenticates and selects the two installations. Argument parsing, source discovery, measurement, library identity, interop, Report parsing, document loading and rendering remain outside the proof.

The SDK projects and analyzer resources derive from [trureturing-tools](https://github.com/the-omega-institute/trureturing-tools/tree/5a17078b4607192c1d45da7fd22163f6f5ab818f/tools). The [KaTeX license](tools/StrataLint.Scribe/Vendor/Katex/LICENSE) accompanies its embedded parser. See [Chrono Harness maintenance](.chrono-harness/USAGE.md) for repository setup.
