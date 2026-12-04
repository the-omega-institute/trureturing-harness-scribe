#!/usr/bin/env bash
set -euo pipefail
if [[ $# != 2 ]]; then
  echo 'usage: package-scribe.sh HELPER_DIRECTORY OUTPUT_TAR_GZ' >&2
  exit 2
fi
helpers=$1
output=$2
component=$(cd "$(dirname "$0")/../.." && pwd -P)
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
name=trureturing-scribe
git -C "$component" archive --prefix="$name/" HEAD | tar -x -C "$stage"
mkdir "$stage/$name/libexec"
for platform in linux-x86_64 linux-aarch64 macos-aarch64; do
  binary=tools-release-members-$platform
  if [[ ! -f "$helpers/$binary" ]]; then
    printf 'Missing Scribe planner executable %s\n' "$helpers/$binary" >&2
    exit 2
  fi
  install -m 755 "$helpers/$binary" "$stage/$name/libexec/$binary"
done
tar -C "$stage" -czf "$output" "$name"
