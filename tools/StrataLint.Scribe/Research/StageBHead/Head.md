# Stage B — lane `op-{{lane}}` (#{{issue}}): freeze the settling {{delivery}} and open a Draft PR

{{scope}}

- **SDK host.** In the same shell as every `make`, first run `export DOTNET_ROOT="$(dirname "$(python3 -c 'import os,shutil;print(os.path.realpath(shutil.which("dotnet")))')")"`.
- **Worktree.** `{{tree}}`, branch `{{branch}}`.
- **Delivery.** All uncommitted; the new files are:
  - the settling module `{{module}}.lean` (`open-problem-resolution (#{{issue}}; {{settlement}})`, `generality: {{generality}}`, {{utility}});
  - one Scribe per module;
  - the Reg mirrors, if any registration decodes;
  - {{note}} (check that no other note on dev owns the DOI).
- **Envelopes.** The Stage A envelope and the approving mirror are named in the "Pre-freeze review identity" block below.
- **Doors.**
  1. Sync with dev (the block below), merging `origin/dev` first.
  2. Run the reuse sweep against fresh `origin/dev`, then `make emit` twice (the second changes 0 files), and commit the Phase A source.
  3. **Freezes, in import order,** each with `B="$(git merge-base HEAD origin/dev)"` pinned once before the first door:
     - the settling freeze: `make deposit-uncovered GID={{module}}.result BASE="$B"`;
  - Commit all door output in ONE builder commit, with no commit between the doors. Never hand-edit `Golden/**`.
- **Escape audit.** Every new public theorem and every published owner declaration is an audit target.{{exemption}} Report whether each Reg registration decodes at the delivered head from the scoped report. Confirm the required CI run matches the pushed delivery SHA and take its `current` job ID. Fetch the full raw job log with `gh api "repos/the-omega-institute/trureturing/actions/jobs/<current-job-id>/logs"` and read the `DTR-` lines for each audit target. Report each finding with the run id and job id. Until that reading exists the registration is pending. Never write `declared_validated` without that CI reading. Every target without a `declared_validated` registration goes in one unfinished-audit issue, linked from each module comment, the dossier and the PR body.
- **Dossier.** `Problems/{{dossier}}.md`, with one `OpenProblemResolutionClaim` ({{settlement}}) on the settling node. Its Triage covers every item of the lane target and gives the literature status (completeness `ASSUMED-UNVERIFIED`).
- **PR body.**
  - The judgement table has one row per public theorem of the delivered modules: `proof_shape`, `escape_witness`, consumers, and direct frozen dependencies. Generate it by script from the compiled proof terms as owning-module GID + full Lean name + declaration `statement_id`.
  - Also give each module's `admission_basis`.
  - The provenance carries the mixing sentence exactly: "Review mixing: each round uses three codex-cli verification seats that run one after the other on the same worktree, each blind to the other seats' results within the round; every verdict counts and a reject opens a new round; no model-diversity claim is made."
  - {{provenance}}
  - The body states only current results; no implementation chronology.
- **Review layout.** The standing section is exactly the block in the procedure below: the round-1 zero-tally line and the round-1 layout line. Open the PR with `DRAFT=1`.
- **Push.** Run `LEAN4_GUARDRAILS_BYPASS=1 git push origin {{branch}}`, then verify with `git ls-remote`. Never force-push.
