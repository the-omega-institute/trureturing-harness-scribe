

## Escape audit (CLAUDE.md §3.9 at origin/dev; binding)
Each newly authored public D5 `theorem`/`lemma` in the delivery is an audit target. The designated refutation result (`utility: … basis=refutes; result=…`) is exempt.

**Refutation-only modules.** If the only public theorem is that exempt result, state it in one sentence in the module comment, the dossier and the PR body: "The public result is the designated refutation result (`basis=refutes`) and is exempt from four-slot escape registration (CLAUDE.md §3.9)."

**For every other audit target**, attempt a faithful four-slot registration in the same delivery:
- Write `Reg/D5/<the module's mirrored path>.lean`, using a typed `Contract.Registration` whose `readout` applies an already-enrolled template.
- Search `Reg/Support/**`, for example `PointwiseEqualityRegistrations`, `PointwiseOrderRegistrations`, `GuardedEqualityRegistrations`, `IffRegistrations`, `ExistentialWitnessRegistrationTemplates` and `DependentFamily`, and the existing `Reg/D5/**` mirrors for a template that lawfully reads the theorem's statement.
- Follow `skills/codex-formalize/SKILL.md` "Escape-audit delivery" and spec A5.5/A5.6.
- Compile the Reg module through `make lean LEAN_TARGETS="<the delivered modules and every frozen module you re-pin, dotted>"`.
- Before the push, record the registration as "pending CI reading"; never write `declared_validated` without the CI reading.
- After pushing the delivery head, confirm the required CI run matches the pushed SHA and take its `current` job ID. Fetch the full raw job log with `gh api "repos/the-omega-institute/trureturing/actions/jobs/<current-job-id>/logs"` and read the `DTR-` lines for each audit target. Report each finding with the run id and job id. `DTR-Declared` means complete.

**If registration is missing, invalid or blocked** (no lawful template, failed E1–E8 or bridge checks, or missing evidence):
- Open one issue for this delivery, or reuse the lane's existing one: `gh issue create --title "Escape audit unfinished: <module>" --body-file …`.
- Name each audit target, the concrete template gap or failure verdict with its readings (for example `DTR-Unregistered` from the required CI `current` job for the pushed delivery head, with its run id and job id), and the missing evidence.
- Link the issue in the module comment (one line), the dossier and the PR body, and state that the escape audit is unfinished.
- Continue the delivery.

**Never:**
- modify the judge (`tools/**`, inspector, judge Interface/Impl packages);
- force a wrong template;
- weaken a theorem or add bind-only wrappers;
- claim `declared_validated` without the compiled evidence and the CI reading.

Report registration as complete or unfinished with its linked issue; never write "paused".

## Directory capacity (SL-003)
Before adding a file, count the target directory on fresh `origin/dev` (`git ls-tree --name-only origin/dev <dir>/ | wc -l`); the admission limit is 96 entries. `Library/Quantum` (96) and `Library/QuantumStates` (97) are full: put a new quantum note in a registered Library domain directory with room, such as `Library/QuantumBounds/` or `Library/QuantumChannels/` (count it first); never add a file to a directory that already holds 96 or more entries.

## Foreign projections
`make emit` may rewrite projections of other deliveries (e.g. `Blueprint/D5/S3/VertexAlgebra/MonsterTwistedOctonionNorm.md`). Before every commit, `git diff --name-only origin/dev...HEAD -- Blueprint; git diff --name-only -- Blueprint` must name only this lane's `.scribe.cs`/`.md`; restore any other path to the exact `origin/dev` bytes (`git checkout origin/dev -- <path>`). A delivery that changes another module's projection is a blocking review finding.

## Scribe binders
**Same-delivery owners (reuse sweep).** Check every helper and every closed local `have` also against every other declaration of this delivery (all delivered modules, private included): a local fact that restates an earlier declaration of the delivery, or a specialization of it, is replaced by an application of that declaration (move the declaration earlier if needed; it stays private unless another module consumes it). `exact?` does not see private same-module declarations, so test each candidate by a compiled direct application.

**The settling theorem shows its full statement.** The Scribe node of `result` (and of every public theorem) renders the full proposition it proves: for `result : claim` (or `¬ claim`) the formula expands the claim's body (for instance through a `ClaimBody()` helper shared with the `claim` definition node), never `X("claim")` or another bare reference to the name. A theorem node whose formula is only the name of a definition is a blocking mirror finding.

Every formula in the Scribe mirror is closed: (1) each public definition's displayed formula binds ALL of its parameters with their types (e.g. `∀ (V : Type) (G : SimpleGraph V) (C : Finset V), condense G C = …`), never leaving `V`, `G`, `C` free; (2) Lean instance arguments (`[Fintype V]`, `[DecidableEq V]`, `[Group G]`) are rendered as anonymous bracket items (`Seq(…, OpenBracket, Call("Fintype", v), CloseBracket, …)`), NEVER as named binders (`All("FV", Call("Fintype", v), …)` leaves `FV` unused and is a FAIL); (3) every named binder occurs in its body. Before Stage A ends, read the emitted `.md` formula by formula and check (1)–(3).

## What the settlement shows (CLAUDE.md §3.6)
The `Problems/` dossier states the new information the settlement yields, each statement marked proved in this module, computed (with the command) or open. Refuted: the failure mechanism (which hypothesis or structure the witness breaks) and the nearest statements that survive. Proved: the decisive mechanism (identity, invariant, estimate) and how far it extends (relaxed hypotheses, sharpness, neighbouring questions the argument settles). Both: what changes for the source's other results that relied on the conjecture. Write it inside the dossier's `## Triage` section as a `### What the settlement shows` subsection: the dossier's `##` sections are a closed set (Problem, Motivation, Gap, Route, Falsifier, Evidence, Triage, ASSUMED-UNVERIFIED) and a new `##` heading fails the Problems catalog check. Do not add new statements to this module; list follow-up candidates in the envelope under `follow_up_candidates`.

## Reuse every existing declaration (CLAUDE.md §3.1, §4.3)
Before writing any `def`, `abbrev`, `instance` (named or anonymous), `structure` or `notation`, public or private, fetch `origin/dev` and search for an existing one by content: the modules you import and their D5 owners (an imported module that already provides the `Fintype`/`DecidableEq` instance or the operator is the most frequent duplicate), `git grep origin/dev -- D5` for the defining expression and its equivalent textbook forms (`Matrix.circulant` for a shift, `Matrix.vecMulVec v (star v)` for a rank-one projector, `Matrix.diagonal (Pi.single k 1)` for a basis state), and pinned Mathlib. If one exists, use it directly (remove `private` at the owner if needed; no wrapper or forwarding lemma). List every searched declaration with command, exit code and hit in the PR body search trace.

## PR body session line (CLAUDE.md §5.2)
