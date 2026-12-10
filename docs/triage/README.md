# Triage notes: repo review top five (2026-12-03)

Source: `docs/review/2026-12-03-repo-review.md` items R1-R5. Produced with `/triage-issue` and fixed on branch
`fix/repo-review-top5`.

These notes were written before the repository had a GitHub remote, so the issue bodies live here instead of as GitHub
issues. They remain the record.

Process deviations from the skill, all deliberate:
- **One worktree.** All five fixes share one worktree (`../MimVnaRetrieval-repo-review-top5`) because they touch
  overlapping files (`Repository.cs`, `IntakeWorker.cs`, `Options.cs`).
- **One Pass 1 agent per issue.** Each issue got one Explore agent covering the symptom trace, alternative
  hypotheses and the impact on callers, instead of 2-3. Git history is two commits, so a history agent would have
  added nothing.
- **No Pass 2.** Every Pass 1 agent reached HIGH confidence on the root cause, so no follow-up pass was needed.
- **No advisor review (Step 5b).** No `advisor` tool was available in this session.

Vault notes consulted (Step 2b):
- `[[guard-keyed-on-mutable-field-is-bypassable]]` (R1): the guard is an atomic conditional `UPDATE` in SQL, not a
  status check on an object already in memory.
- `[[ps51-parse-breaks-from-non-ascii-and-backslash-escapes]]` (R4): the script and its module are kept ASCII-only,
  with a test enforcing it and a parse test under 5.1.
- `[[fix-removes-test-failure-inducer-vacuous-green]]`: every new test was run red against the unfixed code
  before the fix, apart from the new seams noted in each file.

Test commands (the feedback loop):

```
dotnet test MimVnaRetrieval.sln                                         # xUnit; needs SQL Server LocalDB (MSSQLLocalDB)
powershell.exe -NoProfile -Command "Invoke-Pester -Path tests/deploy"   # Pester 3.4 under Windows PowerShell 5.1
```

| # | File | Result |
|---|---|---|
| R1 | [r1-transfer-cas.md](r1-transfer-cas.md) | fixed |
| R2 | [r2-guard-connection-leak.md](r2-guard-connection-leak.md) | fixed |
| R3 | [r3-original-jobfile-exposure.md](r3-original-jobfile-exposure.md) | fixed |
| R4 | [r4-deploy-script.md](r4-deploy-script.md) | fixed |
| R5 | [r5-intake-date-crash.md](r5-intake-date-crash.md) | fixed |

Later triage, one note per GitHub issue:

| Issue | File | Result |
|---|---|---|
| #1 | [copy-count-false-failure.md](copy-count-false-failure.md) | fixed on `fix/copy-count-false-failure` |
