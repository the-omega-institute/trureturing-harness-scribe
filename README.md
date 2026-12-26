# trureturing Scribe

This repository builds the C# renderer used by `make emit` in trureturing. The host supplies its Blueprint sources, library and frozen state, projection fixtures, and scoped Lean report. Run `trureturing-scribe emit` from the host checkout. `PATHS` selects a NUL-delimited list of changed source paths. The C# workflow asks the host to prepare the scoped Lean report and emits Markdown through the checked report consumer.

The SDK version is in `global.json`. The renderer, its four referenced projects, analyzer resources and NuGet locks come from [trureturing-tools at 5a17078](https://github.com/the-omega-institute/trureturing-tools/tree/5a17078b4607192c1d45da7fd22163f6f5ab818f/tools). The KaTeX distribution includes its own license in `tools/StrataLint.Scribe/Vendor/Katex`.

```sh
dotnet restore tools/StrataLint.Scribe/StrataLint.Scribe.csproj --locked-mode
dotnet build tools/StrataLint.Scribe/StrataLint.Scribe.csproj --no-restore -c Release
```

The renderer reads both projection fixture schemas in the selected host’s `Golden/Projection` directory. See the [Chrono Harness installation guide](.chrono-harness/USAGE.md) for repository maintenance tools.

The C# `resources verify-release --dir DIRECTORY` entry compiles its embedded `verification/resource-manifest.rs` with `rustup run 1.95.0 rustc`. Install the toolchain with `rustup toolchain install 1.95.0 --profile minimal`. The same production Rust function checks both the ZIP and the pack embedded in the DLL. It accepts exactly when the requested and observed lists agree in length, path identity and complete SHA-256, and each identity occurs once. An empty manifest with an empty archive is valid. C# reads the ZIP, resolves the carrier, hashes each resource and checks its document semantics. The Rust adapter interns path names in one shared table and sorts both lists while retaining duplicates. Verus verifies the decision over those observations.

Run `bin/trureturing-scribe emit`, `bin/trureturing-scribe release`, or `bin/trureturing-scribe filemap [--check]` from the consuming checkout. The filemap command writes the manifest projection to `Generated/FILEMAP.md`. Pass `--check` to compare the existing Markdown bytes. The release command generates and validates the local ZIP and managed carrier under `Generated/scribe-release`.

`bin/trureturing-scribe lean-inputs --paths-from FILE` selects definitions in a consumer checkout and writes one dotted Lean module per line. Use `-` to read the path manifest from standard input. Build and restore diagnostics go to stderr. The optional `compiled_project_sources_sha256` in `Meta/ReportProducers/scribe-published-inputs.json` binds the compiler's complete set of Scribe-owned C# source documents. The running assembly reads its embedded portable PDB. For each project-relative repository path, ordered ordinally, the digest covers its UTF-8 path, a NUL byte, its lowercase SHA-256 in ASCII, and a newline. The required Scribe source glob accepts those authenticated paths and still selects matching host changes. SDK admission reads the fork’s architecture rules when that directory is present and otherwise uses the three rule files shipped with the renderer.

Both ordinary and affected `--paths-from` commands require the matching packaged helper, including for empty input. The CLI reads the file or standard input and sends a little-endian 32-bit count followed by that many UTF-16LE units. The helper splits at NUL, trims Unicode White_Space at field boundaries, drops empty fields and returns distinct paths in UTF-16 ordinal order. Case, internal whitespace, slashes and leading `./` are preserved. A failed helper or invalid frame stops the command with exit 2 and no result. Empty scope fails ordinary selection. An empty change list permits an empty affected plan.

The ordinary `lean-paths` reply contains a 32-bit count followed by pairs of 32-bit start and exclusive end offsets in the original units. All integers use little-endian encoding. The affected command calls `lean-affected base` or `lean-affected no-base` once, according to the presence of the base argument. The first reply byte selects the operation.

| Byte | Payload and use |
| --- | --- |
| 0 | The ordinary ranges supply the entire change list. No archive comparison is requested. |
| 1 | No payload. The exact path `Meta/tools-release.json` requires a base commit. |
| 2 | The ordinary ranges are followed by the pin position, retained count and retained indices, all zero-based positions or counts encoded as 32-bit integers. The planner appends the archive comparison to the retained paths. |

Verus checks the field scan, key set and strict adjacent ordering in `verification/lean_paths.rs`. For affected plans, `verification/release_paths.rs` proves the route from the selected paths and base presence, the stable exclusion of paths starting with `tools/` during expansion, and the position of the exact pin in that retained prefix. The CLI uses the original explicit list for Inspector reuse. It validates the full expanded change set for invalid paths and collisions before removing the indexed pin from the semantic set. The proof assumes the input units and ends at the ranges, route and indices. Process transport, wire conversion, repository reads, archive comparison and application of the indices are tested separately. The typed GID and TruthAnchor readers and the projection snapshot command are separate consumers.

When changes seed an import traversal, the installed selector runs `lean-consumers`. Scribe supplies snapshot paths, import and utility references as per-call IDs, the seeds in discovery order and whether each seed has frozen state. The selector reverses the edges and walks the least set of consumers. A deleted source still triggers its importers. A missing source with frozen state rejects the plan. Live report modules go to `targets` and tooling modules to `programs`. The reader combines the result with mirror, definition, projection and axiom-debt inputs.

The binary request uses little-endian 32-bit counts and IDs. The header gives the number of IDs, seeds and source rows. One frozen flag byte follows for each seed, numbered from zero. Each source row contains its ID, length-prefixed UTF-8 path and a counted list of dependency IDs. Success returns zero and one byte per ID (0 omitted, 1 report, 2 program). A missing frozen module returns 3 and the first such seed ID. The reader rejects truncated or malformed frames and helper failures.

Verus verifies stable breadth-first discovery, bounds, uniqueness and least closure over the supplied adjacency in `verification/closure.rs`. It also verifies path classification, complete routing of reached IDs and first missing frozen rejection in `verification/affected.rs`. Snapshot loading, import parsing, ID assignment, graph construction, transport and final plan assembly remain outside those proofs.

`lean-inputs --affected --paths-from FILE --base SHA` accepts a name-only comparison. When the aggregate pin, its cached archive, and all effective `tools/` entries are absent from the current snapshot, a matching Scribe release inventory supplies the historical virtual paths. The base still has to contain the aggregate pin with no tracked `tools/` entries. The archive comparator reads and checks the complete cached base archive whenever one exists. Non-tools paths from the comparison continue into Lean selection.

For the two enrolled Inspector handoffs, `--affected` can omit synthetic archive removals from import traversal. Explicit tool changes and changed registration files prevent reuse. The planner sends the helper one pair of bytes per authenticated module, recording membership in the expanded changes and presence in the effective sources. Verus checks that the native decision requires both facts for each of the 143 modules, the exact frame length, a matching archive and registration, and no overlay. Path enumeration, lookups, hashing, filesystem checks and transport supply trusted observations. A negative verdict retains normal import traversal. Projection still receives all semantic changes.

Both `--affected` and `--projection-affected` authenticate the registered Lean runtime before reading its managed assembly. The packaged planner helper compares the registered and observed provenance digests. After strict JSON decoding, the same helper requires the exact Lean project and original Tools source URL, a nonblank SDK and 40 lowercase hexadecimal revision characters. The URL identifies the producer and is never fetched. Verus checks these decisions on decoded fields. File reads, hashing, decoding, transport, process status and subsequent assembly and symbol checks are outside that proof. An unavailable helper fails the registered check with exit 2. Ordinary path selection does not request producer identity checks.

The shared reader for `Meta/tools-release.json` sends the original bytes and byte count to `tools-release-members-<platform> pin LENGTH`. The helper accepts one UTF-8 JSON object with at most 64 open containers. The last exact `sha256` member after escape decoding must be a string of 64 lowercase hexadecimal digits. Other members have no release semantics. The helper emits exactly 32 binary bytes on success, exits 1 for an invalid pin and exits 2 for a transport error. A malformed pin or unavailable helper stops the affected planner with exit 2 and no plan. An absent pin requires no helper for this operation.

The current snapshot, index and historical readers use the same operation. Engine copies the supplied helper to its consumers. The Scribe build refreshes its direct copy on every build, including when source and output have equal timestamps. The planner uses its result for archive authentication or the existing registered inventory lookup. A present archive still requires a full SHA-256 check. Verus checks cursor progress, the nesting bound and the four-digit Unicode escape conversion used for ASCII matching. It proves the decision on the decoded root, trailing byte count and ordered fields, including the exact bytes returned. Tests cover JSON compatibility. The proof assumes the UTF-8 check, process transport, packaging and archive I/O. This release record carries no typed Scribe document.

For a Linux x86-64 source checkout, build the helper before building the Lean selector or any consumer that reads a Tools pin. Use the matching `linux-aarch64` or `macos-aarch64` suffix on ARM64.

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

For explicit changes, both callers validate the producer registration before invoking `lean-projection`. The selector accepts the registered paths and the changed paths as two counts followed by both lists, in that order. Each path is length-prefixed UTF-8. Lengths and counts are little-endian 32-bit words. Rust matches the exact names, including removed inputs, and returns a single byte. A JSON fixture under `Golden/Projection/` or a registered input other than a Blueprint definition selects reconciliation. The ordinary definition still contributes its own targets. Missing executables, diagnostic output or an invalid reply stop planning.

Verus proves the selection rule for the whole change set, given the path bytes and registered membership observations. Registration expansion, decoding, set lookup and transport are checked by execution. Full reconciliation without a change set remains unconditional.

The `actions/admit-truth-publication` action checks the downloaded record before the host uses its publishing credentials. The workflow supplies the SHA-256 of the record bound to the build or attested archive. The workflow supplies the report source commit and producer pin independently. The production Rust decision also consumes the protected-dev, repository and workflow-run observations. For a workflow completion event it requires success in the same repository. Scheduled and manual runs use the existing protected-branch conditions. An ineligible record exits 1. Invalid arguments exit 2.

The Rust `trureturing-truth-export` command generates the canonical V2 export from the frozen state at the selected commit, the graph's closed nodes/managed edges, and the validated raw Lean report. The issuer supplies these immutable observations before graph annotation and bundle assembly. The exporter computes each module statement ID, dependency-addressed frozen ID, axiom set and declaration annotations. The pinned SDK supplies the relaxed JSON encoder's BMP table. The Rust writer uses it alongside ordinal UTF-16 ordering.

Verus checks the declaration marker emitted by the Rust exporter. It is present exactly when the measured axiom list is empty, the library list is nonempty and every library name is `OmegaInit` or `OmegaMath`. These annotations are used only for the matching frozen module statement. File decoding, the SHA-256 implementation and graph topology are inputs to the native computation.
