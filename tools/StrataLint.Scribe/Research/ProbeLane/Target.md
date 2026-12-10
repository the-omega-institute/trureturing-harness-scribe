Open problem: @short@. Settlement: **@settle@**.

Preregistration: GitHub issue **#@issue@**. It holds the verbatim source, the statement with its proof, the binding Lean conventions, the experiment readings and the literature screen; read it with `gh issue view @issue@ --comments`. The settling module carries `admission_basis: open-problem-resolution (#@issue@; @settle@)`.

**Probe result (the proof to port).** The probe reports kernel-checking the settling `result` with the three standard axioms only; this generator does not verify Lean evidence.
**Scratch sources** (paths reported by the probe):
@scratch@
- **Envelope.** `@env@` is a binding input: `module_plan`, `proof_shapes`, `reuse_table`, `cost_readings`, `items`, `obstructions` and `triage`.

**Modules (binding plan from the probe).** Follow the envelope's `module_plan` (reproduced here):
```json
@plan@
```
- **The settling module** is `@module@`. Its header has the plan's `generality` and `utility`, and the admission basis above.
- **Common rules.**
  - Namespaces follow the files.
  - Every module stays within 1000 lines, 600 s and 9 GB; measure each one.
  - Imports are precise, and each module imports where it consumes.
  - Helpers are private and consumed, or public only where another delivered module consumes them. Report `proof_shape` per declaration, with consumers.
  - Where the plan publishes a frozen private owner, keep its statement and proof. Re-pin it, and run the binding "Frozen importers of published owners" block. Each published owner `theorem`/`lemma` is a new public theorem for the §3.9 escape audit: attempt its Reg registration, or list it by full name in the unfinished-audit issue and name it in the PR body.

**Escape audit.** Every new public theorem is an audit target, except a refutation `result` named by `utility basis=refutes`. For each target, attempt Reg registration, or list it in one unfinished-audit issue linked from the module comments, the dossier and the PR body.

**Reuse sweep.** Before mirror-ready, check every definition by body (generic owners included, concrete data exempt), every helper and every closed local `have` against frozen D5 owners (private included) and pinned Mathlib. The preregistered conventions are literal and exempt from rewriting.

**Delivery shape.**
- **Library note.** One note for the source (DOI, or arXiv URL with version, as on #@issue@). Put it in a Library directory with room: count first, because directories at 96 entries are full.
- **Scribe.** One Scribe per delivered module. The settling node uses `FromRepo(<the note>)`, and the `result` node displays the expanded claim.
- **Dossier.** Stage B adds `Problems/@slug@.md`, with one `OpenProblemResolutionClaim` (@settle@).

**Triage items** (each with one evidence kind per claim), from the probe's `triage` and the issue's "Beyond the settlement" section:
```json
@triage@
```
- **Experiment.** Cite the experiment named on #@issue@ (repository, commit, sha256, exit code); embed no program text.
- **Literature.** As recorded on #@issue@; completeness is `ASSUMED-UNVERIFIED`.
