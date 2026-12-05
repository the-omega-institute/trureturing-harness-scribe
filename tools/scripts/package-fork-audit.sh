#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/../.." && pwd -P)
output=$(cd "${1:?expected an existing output directory}" && pwd -P)
case "$(uname -s)/$(uname -m)" in
  Linux/x86_64) platform=linux-x86_64; extension=so ;;
  Linux/aarch64) platform=linux-aarch64; extension=so ;;
  Darwin/arm64) platform=macos-aarch64; extension=dylib ;;
  *) echo 'Unsupported fork audit platform' >&2; exit 2 ;;
esac

scratch=$(mktemp -d "$output/.fork-audit.XXXXXXXX")
trap 'rm -rf -- "$scratch"' EXIT
name=trureturing-scribe-fork-audit
package="$scratch/$name"
mkdir -p "$package/bin" "$package/lib"
cd "$root"
policy=tools/fork-audit-policy/Cargo.toml
project=tools/StrataLint.Scribe/StrataLint.Scribe.csproj
cargo +1.95.0 test --locked --manifest-path "$policy" --target-dir "$scratch/rust"
cargo +1.95.0 build --locked --release --manifest-path "$policy" --target-dir "$scratch/rust"
dotnet restore "$project" --locked-mode
dotnet publish "$project" --no-restore -c Release --self-contained false -p:UseAppHost=false \
    -p:ScribeBundleSdkAnalyzers=true -o "$package/lib"
cp "$scratch/rust/release/libtrureturing_fork_audit_policy.$extension" "$package/lib/"
cp "bin/$name" "$package/bin/"
cp LICENSE "$package/"
asset="$name-$platform.tar.gz"
tar -czf "$scratch/$asset" -C "$scratch" "$name"
mv -f "$scratch/$asset" "$output/$asset"
