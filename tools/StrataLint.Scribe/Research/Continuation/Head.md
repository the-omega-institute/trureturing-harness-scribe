# Stage A continuation {{suffix}} — lane `op-{{lane}}` (#{{issue}}): {{count}} mirror findings plus the self-sweep, then stop at mirror-ready (binding; overrides every earlier head below)

The pre-freeze mirror (`{{envelope}}`, verdict reject) found {{count}} blocking findings; read its `blocking_findings` (exact fix texts, routes) before editing.

1. **Preconditions.** Preserve the Stage A delivery in `{{worktree}}`: commit any uncommitted delivery as a WIP checkpoint first. Then run `git fetch origin dev && git merge --no-edit origin/dev` (an ordinary merge commit; no rebase, reset, cherry-pick or force push). On a conflict keep this lane's delivered files and dev's version of every other file, and report each resolved path. Otherwise stop with `open` and the readings.
2. **The findings.** Apply all of them:
{{items}}
3. **Touched frozen owners.** A touched frozen owner may differ from `origin/dev` only by removed `private` keywords, moved definitions and required diagnostic deletions: no comment, label or audit-sentence edits in it (audit disclosures live in the new modules, the dossier and the PR body). Check with `git diff origin/dev -- <owner>`.
4. **Self-sweep.** Run the self-sweep below over every declaration this delivery adds or edits, and apply every hit.
5. **Verify every touched module**, each with EXIT: `make lean LEAN_TARGETS="<every module the delivery changes or adds>"`{{owners}}; `test -s Meta/research-header-check/mise.toml && MISE_ACTIVATE_AGGRESSIVE=1 mise --quiet -C Meta/research-header-check exec http:trureturing-admission -- /bin/sh -c 'CDPATH= cd "$1" && shift && exec /usr/bin/env "$@"' env-in-directory "$PWD" trureturing-admission header-check "$MOD.lean"` for every new module; `#print axioms result` in scratch; the Scribe build.
6. **Stop.** Leave the delivery uncommitted. Stop with `verdict: mirror-ready` and the usual Stage A envelope, including the self-sweep table. Run no freeze door, commit or push.

