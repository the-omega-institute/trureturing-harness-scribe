# Fetch package verification

The Scribe packaging job owns the [checker](../../tools/package-notices/src/main.rs).
The managed SDK restores and publishes the reader. The checker needs files and
metadata only. It never loads the reader or evaluates a Scribe document.

```text
Checkout pins + lock + SDK assets + signed NuGet bytes + Rust docs
     |                     |                        |
     |                     +--> selected rows       +--> notice bytes
     v                             |                         |
expected paths and hashes          |                     stage only
     |                             |                         v
     +--> compare files <----------+----------------- package directory
                                   |                         |
              referenced DLL versions + restore              |
                     |                                       |
                     v                                       v
              expected tables  <-------------------- shipped .deps.json
```

## Inputs and consumers

The [renderer matrix](../../.github/workflows/scribe.yml) builds with the
locked Cargo manifest, runs Rust tests, stages generated notices after publish,
and runs the same verifier in `test` mode after tar extraction. A failure stops
upload. The [proof job](../../.github/workflows/verify-resource-manifest.yml)
checks the module imported by that binary. The checker executable stays outside
the archive. The installed fetch smoke test runs separately. See the
[local check command](../../README.md#fetch-archive-notices).

| Scribe packaging source | Inputs and operation | Consumer |
| --- | --- | --- |
| `tools/package-notices/Cargo.toml`, `Cargo.lock` | Rust 1.95.0, registry sources and checksums | Cargo build and tests |
| `src/pins.rs` | Reviewed archive SHA-256 values in index order, source notices and embedded KaTeX pins | Inventory |
| `src/nuget.rs` | Scribe lock, single SDK package folder, target assets, signed ZIPs, nuspecs and Rust notices | Staged index, licenses, files and runtime hashes |
| `src/main.rs` | Five DLL/PDB pairs, runtime config, dependency file, architecture text files, fetch, notices and NuGet payloads | Check paths, regular files, pins and extras before graph validation |
| `src/assembly.rs` | Referenced DLL Assembly row and the System.Reflection file version attribute | Project and package runtime versions |
| `src/json.rs` | JSON byte stream, unique decoded keys, arbitrary-precision numbers and recursively sorted object serialization | Restore inputs and graph comparison |
| `src/graph.rs` | Entry project, project references, runtime rows and resolved edges, resource locales, native targets with SDK zero file version | Independent active target and libraries tables |
| `src/decision.rs`, `verification/bytes.rs` | Byte strings, ordered file observations and canonical JSON | Production selection, membership, comparison and rejection |
| `src/rejection.rs` | Verified files copied to a temporary directory | Extracted archive rejection and recovery checks |
| `src/tests.rs` and unit tests in the modules above | Rust fixtures and disposable files | Cargo test |

Relative `src/` paths refer to `tools/package-notices/`. Each invocation reads
the pinned archives and hashes selected payloads. The archive test also copies
the expected files and repeats verification after mutations. Build cost depends
on the runner and Cargo cache. No checker cache is required at installation.

## Verification boundary

Verus checks exact bytes, locked version and restore hash agreement, runtime
row selection, the analyzer exception, font and notice selection, first matching
ID or absence, and the first missing or mismatched file in the supplied order.
Library disagreement wins over target disagreement. Acceptance requires equal
library encodings, the required framework and equal active target encodings.
The runtime package set comparison uses sorted versioned keys. Dependency
references select the restored version by ID and omit build-only rows.
The published JSON supplies neither expected table.

The byte reader checks syntax in input order, including escapes and the
combined object and array depth limit of 64. Positions count bytes from
the start of each line. A UTF-8 BOM is invalid. The reader records the
first duplicate decoded name in each object as it closes. Syntax errors
inside the root take priority over name errors. Name errors take priority
over trailing data. Numbers use `serde_json` with `arbitrary_precision`.
No floating-point conversion is needed to accept a numeric token.

The manifest reader retains `runtimeTarget`, `libraries` and `targets` for
comparison and for mutations on disposable test copies. Other top-level
values undergo the same syntax, depth and key checks. Their string contents
need no Unicode conversion. Selected strings must decode to Unicode.
The checker leaves the supplied dependency manifest untouched.

File checks compare the observed prefix before returning a later read error.
Extra files are visited breadth first in directory enumeration order.
Assembly identity is required. The Unix file version comes from an optional
attribute and defaults to zero when no usable version is present. Rust tests
and comparisons with the SDK exercise these acquisition rules.

The proofs assume faithful input acquisition and encoding. These include
filesystem observations in an exclusive staging directory, SDK restore and
publish, SHA-256 (`sha2`), ZIP decompression (`zip`), nuspec XML (`roxmltree`),
JSON syntax, name validation and encoding (`json.rs`, `serde_json`), PE and CLI decoding
(`cildec`), attribute interpretation, path mapping, graph construction and
temporary file replacement (`tempfile`). The verifier checks archive bytes
against reviewed hashes. It does not authenticate NuGet signatures itself.
First-party binaries have no independent content pins. The entry DLL has an
empty runtime record, and the SDK versions for referenced DLLs come from the
published files. The checker does not validate arbitrary IL or Win32 resources.

Each generated notice replaces its destination after a complete write. A
process interruption can leave an incomplete set or a temporary file. Discard
that staging directory and repeat the job from the same revision. To roll back
the build, use the previous checkout with its own workflow, restore and archive
inputs. Never upload a partially checked package.
