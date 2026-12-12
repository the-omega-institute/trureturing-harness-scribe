#!/bin/sh
set -eu

project=tools/tests/StrataLint.Scribe.Tests/StrataLint.Scribe.Tests.csproj
if [ -n "${TRURETURING_SCRIBE_TEST_CHECKOUT:-}" ]; then
    exec dotnet test "$project" --no-restore -c Release "$@"
fi

checkout=$(mktemp -d)
trap 'rm -rf "$checkout"' EXIT
revision=85857ce8e90e3141aac4f78b7af74303c9209a1c
git -C "$checkout" init --quiet
git -C "$checkout" remote add origin https://github.com/the-omega-institute/trureturing.git
git -C "$checkout" sparse-checkout set --no-cone \
    '/CLAUDE.md' '/.editorconfig' '/Directory.Build.props' '/Directory.Packages.props' \
    '/lakefile.toml' '/global.json' '/Meta/' '/Golden/Projection/' '/Blueprint/**/*.scribe.cs' \
    '/D5/S1/Solenoid/HiddenFiberCompact.lean'
git -C "$checkout" fetch --quiet --depth=1 --no-tags --filter=blob:none origin "$revision"
git -C "$checkout" checkout --quiet --detach "$revision"
TRURETURING_SCRIBE_TEST_CHECKOUT="$checkout" dotnet test "$project" --no-restore -c Release "$@"
