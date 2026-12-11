## Worktree
`{{worktree}}` (branch `{{branch}}`, created from `origin/dev` by `make worktree`; reused by every stage of this lane). Toolchain: `eval "$(sed -n '/^export PATH=/p' tools/scripts/local-harness-gate.sh)"`, then `make -C tools dotnet` once. `git status --short` must be empty before you start (Stage A) or must contain exactly Stage A's files (Stage B).
