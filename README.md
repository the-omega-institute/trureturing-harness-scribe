# trureturing Scribe

This repository builds the C# renderer used by `make emit` in trureturing. The host supplies its Blueprint sources, library and frozen state, projection fixtures, and scoped Lean report. Run the component's `tools/scripts/scribe.sh emit` from the host checkout. `PATHS` selects a NUL-delimited list of changed source paths. The script delegates scoped Lean report preparation to the host.

The SDK version is in `global.json`. The renderer, its four referenced projects, analyzer resources and NuGet locks come from [trureturing-tools at 5a17078](https://github.com/the-omega-institute/trureturing-tools/tree/5a17078b4607192c1d45da7fd22163f6f5ab818f/tools). The KaTeX distribution includes its own license in `tools/StrataLint.Scribe/Vendor/Katex`.

```sh
dotnet restore tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --locked-mode
dotnet test tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj --no-restore -c Release
```

The writer tests use the two projection fixture schemas in `Golden/Projection`. Production reads the selected host's fixtures. See the [Chrono Harness installation guide](.chrono-harness/USAGE.md) for repository maintenance tools.
