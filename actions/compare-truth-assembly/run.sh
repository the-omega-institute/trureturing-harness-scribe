#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 3 ]]; then
  echo 'Usage: run.sh CLEAN_FIXTURE EXPORTER RESULTS_DIRECTORY' >&2
  exit 2
fi

fixture=$(cd "$1" && pwd -P)
exporter=$(cd "$(dirname "$2")" && pwd -P)/$(basename "$2")
mkdir -p "$3"
results=$(cd "$3" && pwd -P)

fixture_root=$(git -C "$fixture" rev-parse --show-toplevel)
changes=$(git -C "$fixture" status --porcelain)
if [[ "$fixture_root" != "$fixture" || -n "$changes" ]]; then
  echo 'The Truth assembly fixture must be a clean Git checkout.' >&2
  exit 2
fi
if [[ ! -f "$exporter" || ! -x "$exporter" ]]; then
  echo 'An executable Truth exporter is required.' >&2
  exit 2
fi

cd "$(dirname "${BASH_SOURCE[0]}")/../.."
project=tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj
dotnet restore --locked-mode "$project"
TRUTH_ASSEMBLY_FIXTURE="$fixture" TRUTH_RELEASE_NATIVE_EXPORTER="$exporter" \
  dotnet test --no-restore -c Release "$project" --filter 'Category=TruthAssemblyComparison' \
    --logger 'trx;LogFileName=comparison.trx' --results-directory "$results" \
    -- RunConfiguration.TreatNoTestsAsError=true
