#!/usr/bin/env bash
set -euo pipefail

publisher=$1
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
mkdir -p "$fixture/bin"
export PATH="$fixture/bin:$PATH"
export GITHUB_OUTPUT="$fixture/output"
export SCRIBE_RELEASE_EVENTS="$fixture/events file"
export SCRIBE_RELEASE_REPO=example/consumer
export TEST_DIGEST
TEST_DIGEST=$(printf '%064d' 7)
target=$(printf '%040d' 3)

cat > "$fixture/bin/trureturing-scribe" <<'SH'
#!/usr/bin/env bash
[[ "$1" == release ]] || exit 2
printf 'resources verify-release: entries=1 totalSha256=%s\n' "$TEST_DIGEST"
SH
cat > "$fixture/bin/chrono-host-release" <<'SH'
#!/usr/bin/env bash
set -eu
[[ "$1" == publish-assets ]]
shift
if [[ -n "${SCRIBE_RELEASE_EVENTS:-}" ]]; then
    [[ "$1" == --events && "$2" == "$SCRIBE_RELEASE_EVENTS" ]]
    printf 'event written by transport\n' > "$2"
    shift 2
fi
[[ "$1" == example/consumer && "$2" == "pack-$TEST_DIGEST" ]]
printf '%s\n' "$TEST_RECEIPT"
exit "${TEST_RESULT:-0}"
SH
chmod +x "$fixture/bin/"*

for action in published reused; do
    printf 'prior=step-output\n' > "$GITHUB_OUTPUT"
    TEST_RECEIPT="$action pack-$TEST_DIGEST" "$publisher" "$fixture" --target "$target" --prefix pack
    diff -u <(printf 'prior=step-output\ndigest=%s\n' "$TEST_DIGEST") "$GITHUB_OUTPUT"
done

for result in 0 9; do
    : > "$GITHUB_OUTPUT"
    rm -f -- "$SCRIBE_RELEASE_EVENTS"
    if TEST_RESULT=$result TEST_RECEIPT='published wrong-tag' "$publisher" "$fixture" --target "$target" --prefix pack; then
        exit 1
    fi
    [[ ! -s "$GITHUB_OUTPUT" && -s "$SCRIBE_RELEASE_EVENTS" ]]
done

unset SCRIBE_RELEASE_EVENTS GITHUB_OUTPUT
TEST_RECEIPT="reused pack-$TEST_DIGEST" "$publisher" "$fixture" --target "$target" --prefix pack
