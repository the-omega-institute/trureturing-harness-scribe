# trureturing Scribe

This repository builds the C# renderer used by `make emit` in trureturing. The host supplies its Blueprint sources, library and frozen state, projection fixtures, and scoped Lean report. Run the component's `tools/scripts/scribe.sh emit` from the host checkout. `PATHS` selects a NUL-delimited list of changed source paths. The script delegates scoped Lean report preparation to the host.

The SDK version is in `global.json`. The renderer, its four referenced projects, analyzer resources and NuGet locks come from [trureturing-tools at 5a17078](https://github.com/the-omega-institute/trureturing-tools/tree/5a17078b4607192c1d45da7fd22163f6f5ab818f/tools). The KaTeX distribution includes its own license in `tools/StrataLint.Scribe/Vendor/Katex`.

```sh
dotnet restore tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --locked-mode
dotnet test tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --no-restore -c Release
```

The writer tests use the two projection fixture schemas in `Golden/Projection`. Production reads the selected host's fixtures. See the [Chrono Harness installation guide](.chrono-harness/USAGE.md) for repository maintenance tools.

The C# `resources verify-release --dir DIRECTORY` entry compiles its embedded `verification/resource-manifest.rs` with `rustup run 1.95.0 rustc`. Install the toolchain with `rustup toolchain install 1.95.0 --profile minimal`. The same production Rust function checks both the ZIP and the pack embedded in the DLL. It accepts exactly when the requested and observed lists agree in length, path identity and complete SHA-256, and each identity occurs once. An empty manifest with an empty archive is valid. C# reads the ZIP, resolves the carrier, hashes each resource and checks its document semantics. The Rust adapter interns path names in one shared table and sorts both lists while retaining duplicates. Verus verifies the decision over those observations.

`tools/Truth.Verify` verifies an unpacked Truth release offline against the caller's SHA-256 identity for the exact SHA256SUMS bytes. Restore and build `tools/Truth.Verify/Truth.Verify.csproj` with the locked dependencies, then run `dotnet tools/Truth.Verify/bin/Release/net10.0/Truth.Verify.dll DIRECTORY sha256:HEX`. The managed reader checks both historical and scheduled manifest schemas, file containment, the source revision and the composition of the graph, export and Lean report. The native Rust verifier checks the five manifest file identities and their digests against SHA256SUMS and against the measured artifacts. Raw Lean report validation hashes a stream. The command reports the verified digest and exits 0 on success. Linux CI tests a published bundle and missing, duplicated and changed artifacts.

Run `bin/trureturing-scribe emit`, `bin/trureturing-scribe release`, or `bin/trureturing-scribe filemap [--check]` from the consuming checkout. The release command generates and validates the local ZIP and managed carrier under `Generated/scribe-release`.

### FILEMAP projection

From the consumer Git checkout, run `trureturing-scribe filemap` to write `Generated/FILEMAP.md` or `trureturing-scribe filemap --check` to compare bytes without writing. The checkout supplies `global.json`, `Blueprint/`, `Meta/FILEMAP.toml` and the explicitly included sibling manifests. The command reads the v6 registry directly. It retains the registered producer name `FileMapEmitter`. The independent conformance and actor queries use their own installed components.

The source installation builds the locked Rust command with Cargo 1.95.0. It requires the Rust toolchain and access to the locked crates on the first build. An explicit `CARGO_TARGET_DIR` selects the build directory. The default is `verification/filemap/target` in the component. The installed projection runs without a .NET SDK, NuGet, a Scribe document or a Tools checkout.

A current projection exits 0 and leaves the file untouched. A stale or missing projection in check mode exits 1. Invalid arguments, manifest rejections and output failures exit 2. Inspect the first diagnostic, correct the input and rerun the same command. After an interrupted write, regenerate and run `--check`. To roll back, restore the previous component selection with its matching checksum and prerequisites, then verify the same manifest. No manifest conversion is required.

On Linux and macOS the reader needs search permission on `Meta/` and read permission on the named documents. It opens them relative to one directory handle without listing the directory. Neither `Meta/` nor a document may be a symbolic link. Documents must be regular files.

Before reading each named document or existing projection, the command takes a nonblocking shared file lock. An exclusive holder causes exit 2 even in check mode on current bytes. Shared holders are compatible with both modes. Each input lock lasts for its read. The writer retains the old projection lock through publication and locks its staging file as well. These advisory locks do not serialize writers or freeze all inputs as one snapshot.

A changed projection requires a writable, searchable real `Generated/` directory. An existing destination must be a readable and writable regular file with one link. The command refuses to replace a symbolic link or split hard links. Even if the file itself is writable, a read-only directory prevents safe replacement. Restore directory access or provide a standalone output file before retrying. Comparing an existing file still requires only read access and a shared lock.

The writer creates an exclusive sibling, writes all bytes and synchronizes the file. Before renaming, it checks the staged contents and access settings, rechecks the prior file and resolves `Generated/` again without following links. A different directory, changed prior contents or changed permissions, including a Linux access ACL change with identical mode bits, prevent replacement. Inspect concurrent changes before retrying. A replacement preserves ordinary permission bits and requires matching owner and group. Linux also preserves the POSIX access ACL. A new file uses normal creation permissions. Creating a missing projection never overwrites a concurrent arrival. If a competing writer is detected, only an identical locked reread counts as current.

On a local filesystem with atomic same-directory rename, a failure before commit leaves the old projection intact. Cleanup of the command's own staging name is best effort. Termination can leave a `.FILEMAP.md.*.tmp` sibling. Retry does not consume or delete another writer's staging file. Remove an orphan only after identifying it and confirming its writer has stopped. An interruption after rename can leave the complete new projection even without a success message. Run `--check` to inspect it. This does not guarantee directory durability after power loss, preserve general extended metadata, or prevent uncooperative writers changing a name, file or permissions after its final observation. These checks and rename are separate operations.

Syntax errors take precedence over duplicate definitions. The command uses recovered parser spans only for diagnostics on rejected inputs. Unmapped errors can retain native parser wording and positions.

The reader checks unquoted numeric tokens in the root and each included document before converting them to values. Binary, octal and hexadecimal integers allow up to 64, 21 and 16 digits respectively. Leading zeroes count and underscores do not. Syntax and lexical failures precede duplicate-key diagnostics. A rejected document leaves the existing projection intact in both write and check modes.

Given the observed file type and lock result, Verus checks the access decision. Given the parent, staging, prior file and access comparisons, it checks the publication guard. Given the measured length, link counts, prior existence and destination comparison, it checks when to refuse, create without replacement or replace. Verus also checks the production byte comparison and action, line endings, role name syntax, projection field and mode rules, node formatting, link lines and the three dependency edges. For the digit sequence supplied after the radix prefix, Verus checks the count of non-underscore bytes and the width decision. Given the parser's error classifications, it checks that duplicate diagnostics are eligible exactly when all reported errors are duplicate definitions. Filesystem operations, TOML parsing and classification, numeric conversion, glob evaluation, schema traversal, ordering, header formatting and diagnostic text remain outside the proofs.

```sh
rustup run 1.95.0 cargo test --locked -j2 --manifest-path verification/filemap/Cargo.toml
rustup run 1.95.0 cargo build --release --locked -j2 --manifest-path verification/filemap/Cargo.toml
```

### Truth publication

The `actions/admit-truth-publication` action checks the downloaded record before the host uses its publishing credentials. The build's offline verifier supplies the SHA-256 of that exact record. The workflow supplies the report source commit and producer pin independently. The production Rust decision also consumes the protected-dev, repository and workflow-run observations. For a workflow completion event it requires success in the same repository. Scheduled and manual runs use the existing protected-branch conditions. An ineligible record exits 1. Invalid arguments exit 2.

The Rust `trureturing-truth-export` command generates the canonical V2 export from the frozen state at the selected commit, the graph's closed nodes/managed edges, and the validated raw Lean report. The issuer supplies these immutable observations before graph annotation and bundle assembly. The exporter computes each module statement ID, dependency-addressed frozen ID, axiom set and declaration annotations. The managed bundle reader checks the result with the shared wire contract. The pinned SDK supplies the relaxed JSON encoder's BMP table. The Rust writer uses it alongside ordinal UTF-16 ordering. CI compares the complete export with the released 20,834-node historical artifact.

Verus checks the declaration marker emitted by the Rust exporter. It is present exactly when the measured axiom list is empty, the library list is nonempty and every library name is `OmegaInit` or `OmegaMath`. These annotations are used only for the matching frozen module statement. File decoding, the SHA-256 implementation and graph topology are inputs to the native computation.
