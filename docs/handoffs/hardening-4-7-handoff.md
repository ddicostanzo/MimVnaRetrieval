# /dev HALT handoff: hardening #4-#7

**Goal.** Close hardening issues #4, #5, #6 and #7 in one `/dev` run. The user authorised auto-merge to `main` and closing #4-#7 after a clean review.

**State.** PR #8 (`feat/hardening-4-7` -> `main`) is open and NOT merged. The worktree is `U:\CodeRepository\Dominic\MimVnaRetrieval-hardening-4-7`. All five plan tasks are COMPLETED and squash-merged on the branch. The build is clean. MimVnaRetrieval.Tests 262/262, DocsBuilder.Tests 282/282. Nothing under `src/` changed.
- Spec: `docs/specs/2026-12-07-hardening-4-7.md`
- Plan: `docs/plans/hardening-4-7/plan.json`
- Log: `docs/plans/hardening-4-7/findings.md` (sections `## review-1` and `## review-loop-pass-1`)

**Why halted.** One BLOCKING finding (F1, PHI guard) can only be fixed by changing the spec:
- Following spec decision #5 CR2-1, `PhiScan.FindMrnHeader` skips any pre-header line whose first CSV-unquoted cell starts with `#`.
- A genuine header such as `"#id",mrn,reference_date` is therefore skipped too. The next data row becomes the "header" and the block's mrn column goes unchecked: no violations, and CountMrnColumns = 0.
- Before PR #8, that header was used and its mrn values were checked, so this is a new silent gap.
- `/dev` rule 2.9.3 forbids patching code against the plan, so this needs a user decision.

**What was tried.** Nothing was patched. The wave review raised F1 as a WARNING, and the orchestrator reclassified it as BLOCKING under the PHI rule. The spec-axis review then showed that the fix contradicts the spec wording. `/code-review high` confirmed F1 as its one important finding.

**Fix options (pick one, then amend the spec):**
1. Skip a quoted-`#` pre-header line only when none of its cells is `mrn`; otherwise treat it as the header. This is the smallest change, and both reviews recommend it.
2. Skip only a quoted line that matches the directive shape the parser accepts (`#MIM ...`).
3. Accept the gap and file it as an issue.

For option 1 or 2:
- Amend spec decision #5 CR2-1 and the task-02 criterion.
- Add a red-first test: `"#id",mrn,reference_date` followed by `R1,NOTSYNTHA,2026-01-01` must yield one "mrn column value" violation.
- Keep the AC7 quoted-directive tests green.

**Deferred and already filed (`hardening`):**
- #9: Blank, malformed holes and comments in holes
- #10: Swap rollback, non-IO exceptions and restore ordering (pre-existing)
- #11: test-precision gaps
- #12: PhiScan prose-block case

**Resume** in a new session seeded by this file:
1. `/dev continue` to fix F1 using the chosen option.
2. `/dev merge`.
3. Close #4-#7. The user authorised closing them for this run.
