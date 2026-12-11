# Triage: COPY marked FAILED on a short job-history series list (issue #1)

## Feedback loop

`dotnet test tests/MimVnaRetrieval.Tests --filter "FullyQualifiedName~A_copy_whose_history"` (LocalDB).
A SUBMITTED COPY meant to move 5 series; MIM's FINISHED job history lists 4. Today:

```
Failed OrchestratorTests.A_copy_whose_history_lists_fewer_series_finishes_with_a_warning
Expected: "FINISHED"
Actual:   "FAILED"
```

## Agent 1: symptom trace

- Hypothesis: the count check is the wrong signal. Confidence MEDIUM (code certain; MIM's reason unknown).
- A COPY is an OR filter of series UIDs (`FilterBuilder.SeriesUids`), chunks of `MaxSeriesPerCopyRequest`, after de-duplication.
  `ExpectedSeriesCount` = chunk size. The requested UIDs are stored per transfer (`mvr.RequestSeries.CopyTransferId`,
  `Repository.GetExpectedCopyUidsAsync`) and already used by reconciliation (`FindMatchingMimJobsAsync`), but not by polling.
- `PollOneAsync` counts raw `Series` entries across all job histories (no distinct, no UID check): a short list fails a
  good copy; a duplicated entry could hide a real miss.
- The API spec defines `JobHistory.series` as "the series that were archived and triggered the job to run", not
  "series delivered". No endpoint can query a destination patient list, so delivery cannot be verified through the API.
- Gaps: no captured job-history JSON for the affected copies; unknown whether MIM omits series already present at the
  destination or de-duplicated by hash, or whether a batch can split across jobs whose IDs are not returned.

## Agent 2: history and tests

- Hypothesis: same as Agent 1; tests did not catch it because no test polls a COPY transfer. Confidence MEDIUM.
- The check, `ExpectedSeriesCount` and chunking all date from the initial import (default chunk size 1, where the list
  can only be 0 or 1). The default was raised to 5 after one pilot run on an empty destination (all 5 of 5).
- `OrchestratorTests` polls only RETRIEVE transfers; its `History` helper gives 0 or 1 series.
- Docs naming the symptom: `known-limitations.md` (verify-or-group), `operator-guide.md` troubleshooting row,
  `process.md` poll outcome table and retry table.

## Cross-reference

Both agents agree. Root cause (HIGH, code level): the service treats MIM's job-history series list as proof of
delivery and fails a COPY on a bare count. Why MIM lists fewer series remains unknown (MIM-side, not decidable here).

## Decision (owner)

When every MIM job FINISHED and some requested series are unlisted: transfer FINISHED, with a warning in
`FailureReason` ("MIM job history lists n of m series; verify the unlisted series at the destination (unlisted: k MOD)"),
audit `COPY_SERIES_UNLISTED`, request COMPLETED carrying the warning in its message. When none of the requested
series is listed, the transfer still FAILS (nothing evidences delivery).

## advisor

No advisor tool in this session; not run.

## review-loop-pass-1

One `/code-review` round over the branch. Fixed:
- BLOCKING: one copy transfer can serve several requests of a job, and its warning reached every one of them, including
  requests whose own series were all listed. Each request now gets a warning built from its own series only.
- A failed request now keeps the warnings from its finished copies (after the failure text).
- Stored series short of `ExpectedSeriesCount` now count as unlisted ("unknown modality") instead of finishing cleanly.
- A copy whose history lists none of the requested series now audits `TRANSFER_FAILED`.
- One query for a copy's stored series (reconciliation and polling share it); tests use UIDs under `1.2.3.4.5.` and a
  `SYNTH` MRN; the operator guide keeps a row for the count-only fallback message.

Each new test was run red against the previous commit's source before the fix.

Deferred (filed as issues) and since done: the job ended `COMPLETED` when copies carried unlisted-series warnings
(issue #10: such a job now closes `COMPLETED_WITH_ISSUES`, with `UNLISTED_COPIES=n` in the audit detail), and many
warnings on one request were cut at the 1000-character message limit (issue #11: past the limit the warnings are
replaced by one summary sentence).
