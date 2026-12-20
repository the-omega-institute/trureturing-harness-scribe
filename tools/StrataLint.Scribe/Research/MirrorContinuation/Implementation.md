# Stage A continuation {{suffix}} — lane `op-{{lane}}` (binding; overrides earlier heads)

Read the rejected pre-freeze mirror `{{envelope}}` and apply all {{count}} blocking findings. Preserve the fixes already in the tree.

1. **Preconditions.** {{precondition}} Report the hash of every delivered file before and after.
2. **Fixes.** Keep each declaration's visibility, label and consumers. If a route does not compile, report its exact error and keep the current proof.
{{findings}}
3. **Neighbour sweep.** Check every other closed local `have` and private helper of the same shape against the named owners and siblings by compiled application; report one row per item.
4. **Build.** Run `make lean LEAN_TARGETS="{{targets}}"`, then `make emit` twice (the second reports 0 changed), the header check and `#print axioms` on every public declaration. Read every emitted formula when a Scribe changes. Use the shared Lean build lock for every Lean invocation.
5. **Return.** `verdict: mirror-ready` with current readings, or `open` with exact readings. Stop before any freeze door.
