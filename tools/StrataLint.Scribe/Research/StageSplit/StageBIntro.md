

You are the Stage-B `implementation_worker` (codex-cli). Worktree `{{wt}}` on branch `{{branch}}` already contains the UNCOMMITTED, mirror-checked `{{module}}.lean`, `Blueprint/{{module}}.scribe.cs` and emitted `Blueprint/{{module}}.md` (`git status --porcelain` shows them). Do NOT rewrite the mathematics or the mirror except for the exact fixes listed under "## Mirror-check fixes" below (if that section is empty, touch nothing). Re-run `make lean LEAN_TARGETS="<the delivered modules and every frozen module you re-pin, dotted>"` (EXIT=0) and `make emit` (EXIT=0) once to confirm the tree, then execute the doors below exactly. Follow `skills/codex-formalize/SKILL.md` Steps 7–8 and `CLAUDE.md` 5⁗. Judge by bare exit codes. Return exactly one result envelope (the original contract, appended).

## Emission order around the door — read this before you touch anything

Stage A left the tree in **Phase A shape**: the module, the mirror **without** any `OpenProblemResolutionClaim`
node, the emitted `.md`, and the `Library/` note if the lane cites literature. Keep it that way through the door.

- **Phase A (before the freeze).** With no claim node and no `Problems/` dossier in the tree: `make lean LEAN_TARGETS="<the delivered modules and every frozen module you re-pin, dotted>"` EXIT=0,
  `make lean-report-scoped LEAN_TARGETS="<the same list>"` EXIT=0, `make emit` twice with the second reporting 0 changed blueprints, then commit the
  source, then — **in the same command as the door** — verify `git merge-base --is-ancestor origin/dev HEAD`,
  run the late dedupe, and run the deposit. A stop at the ancestry check writes no frozen state
  (`frozen_state_written: false`, zero `Golden/Frozen` changes) and is a CONTINUATION at the next attempt, not a
  lane redo.
- **Phase B (after the freeze).** Now add the `OpenProblemResolutionClaim` node to the Scribe and write the
  `Problems/` dossier whose motivation GID names the now-frozen declaration. `make emit` twice again, second run
  0 changed. Then ONE builder commit carrying the door's delta — the module state record, the new
  dossier and the re-emitted mirror — followed by push and `make pr-open AUTO_MERGE=0`.

Two commits, in that order. If you find yourself wanting to emit the claim before the deposit, re-read this: the
validator is asking for a frozen host, and only the door can give it one.

## Mirror-check fixes
<<MIRROR_FIXES>>



**Render check after ANY Stage-B mirror change:** if you add or edit Describe nodes here, then after `make emit` run `grep -n -E '&&|\|\||==|!=|\bdecide\b.*&&' Blueprint/<module>.md` (must be empty — Lean Boolean `&&`/`||`/`==` must be rendered as `∧`/`∨`/`=` inside `Parenthesized`), re-read every new formula, and inspect the scoped door readings: a line `markdown red <your module>.md:…` (KaTeX parse error) or any check naming your module is a STOP-and-fix condition BEFORE `make deposit`; unrelated locale/observe noise is not. 