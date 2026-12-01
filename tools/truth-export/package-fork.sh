#!/usr/bin/env bash
set -euo pipefail
if [[ $# -ne 1 ]]; then
  echo 'Usage: package-fork.sh OUTPUT.tar.gz' >&2
  exit 2
fi
root=$(cd "$(dirname "$0")/../.." && pwd -P)
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
package="$work/trureturing-fork-frozen"
mkdir -p "$package/bin" "$package/libexec"
project="$root/tools/StrataLint.Scribe/StrataLint.Scribe.csproj"
dotnet restore "$project" --locked-mode
dotnet publish "$project" --no-restore --configuration Release --no-self-contained \
  -p:UseAppHost=false --output "$package/lib"
cargo +1.95.0 build --locked --manifest-path "$root/tools/truth-export/Cargo.toml" --release --target-dir "$work/cargo"
cp "$work/cargo/release/trureturing-truth-export" "$package/libexec/"
cp "$root/bin/trureturing-fork-frozen" "$package/bin/"
tar -czf "$1" -C "$work" trureturing-fork-frozen
