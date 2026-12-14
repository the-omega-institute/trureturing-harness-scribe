## Round-1 review layout and standing block (write it into the PR body exactly)

The orchestrator drew the round-1 layout before this dispatch. The PR body's standing section is exactly this block, with HEAD replaced by the delivered head SHA; no pending-verdict rows, no promise of what happens later:

| round | head | seat | carrier | decision |
| --- | --- | --- | --- | --- |

Round 1 tally: 0 approve, 0 reject, 0 abstain (no seat of round 1 has returned). Carried-forward approvals: none. Disagreement adjudication: none.

Round 1 seat layout at `HEAD`: architecture codex-cli, quality codex-cli, tests codex-cli. Review seats are verification seats, which CLAUDE.md §5.11 assigns to codex-cli only, so the round is judged by a single model family. No model-diversity claim is made for this round.

Write no other sentence about review rounds anywhere in the body (no plan or promise about later rounds, no "review standing" line); the tally line and the layout line above are the whole standing section.

After `make pr-open`, run `python3 "${TRURETURING_AGENT_SCRIPTS_ROOT:-$PWD/build/agent-scripts}/tools/scripts/agent/openproblem/standing-check.py" <PR> --round 1` and report its last line; it must be `STANDING_CHECK findings=0` (edit the body and rerun until it is).
