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
if [[ -n "${TEST_BRANCH:-}" ]]; then
    [[ "$1" == --branch-target-output && "$2" == "$GITHUB_OUTPUT" && "$5" == "$TEST_BRANCH" ]]
    printf 'target_commit=%s\n' "$TEST_RESOLVED" >> "$2"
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

for result in 0 9; do
    : > "$GITHUB_OUTPUT"
    status=0
    TEST_BRANCH=dev TEST_RESOLVED="$target" TEST_RESULT="$result" TEST_RECEIPT="published pack-$TEST_DIGEST" \
        "$publisher" "$fixture" --verification-branch dev --prefix pack || status=$?
    [[ "$status" == "$result" ]]
    expected="target_commit=$target"
    if [[ "$result" == 0 ]]; then
        expected+=$'\n'"digest=$TEST_DIGEST"
    fi
    [[ "$(cat "$GITHUB_OUTPUT")" == "$expected" ]]
done

unset SCRIBE_RELEASE_EVENTS GITHUB_OUTPUT
for args in '--verification-branch dev' '--target dev'; do
    status=0
    "$publisher" "$fixture" $args || status=$?
    [[ "$status" == 2 ]]
done
TEST_RECEIPT="reused pack-$TEST_DIGEST" "$publisher" "$fixture" --target "$target" --prefix pack
