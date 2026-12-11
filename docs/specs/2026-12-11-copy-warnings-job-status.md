# Copy warnings: job status (#10) and request-message summary (#11)

## Problem

PR #12 lets a COPY whose MIM job history leaves out some requested series finish `FINISHED`. Its warning goes on the
transfer's `FailureReason`, into a `COPY_SERIES_UNLISTED` audit event, and onto the message of each request whose own
series were unlisted. Two gaps remain:

- **#10.** `CloseJobsAsync` counts only `FAILED` and `REVIEW_REQUIRED` requests as issues, so a job whose copies carry
  these warnings ends plain `COMPLETED`. An operator who looks only at the job status gets no sign that series need
  checking at the destination.
- **#11.** Each warning is about 120 characters. `AppendRequestMessageAsync` cuts the combined message at 1000
  characters with SQL `LEFT`, so on a request with many copy chunks the later warnings are cut mid-sentence. The
  failure path in `CloseRequestAsync` (`"n of m copy transfers failed: ..." + message`, cut at 1000 by
  `SetRequestStatusAsync`) can cut them as well.

## Decisions (made with the user, 2026-12-11)

1. A job with at least one warned copy ends `COMPLETED_WITH_ISSUES`.
2. **Signal.** A warned copy is an `mvr.Transfer` row of the job with `Kind = 'COPY' AND Status = 'FINISHED' AND
   FailureReason IS NOT NULL`. Today `Orchestrator.FinishCopyAsync` is the only path that stores a reason on a
   `FINISHED` transfer. The other `FINISHED` calls pass null; requeue and revert reasons are cleared on submit or
   replaced at terminal; cancel gives `CANCELLED`. A comment at the `FINISHED`-with-warning call says the reason
   is now the job-status signal. The audit trail is not the signal.
3. **Audit detail.** `JOB_COMPLETED_WITH_ISSUES` detail gets `UNLISTED_COPIES=<n>` after the request counts, where n is
   the number of warned copy transfers (a copy shared by several requests counts once). It is added only when n > 0.
4. **Request status does not change.** A request whose copies all finished stays `COMPLETED`, with the warnings in
   its message. No schema change.
5. **Summary (#11).** While the message fits in 1000 characters, warnings are appended one after another as now.
   Once adding one would take the message past 1000, every per-copy warning is replaced by one summary sentence,
   placed after the request's other text:
   `"<k> copies list fewer series than requested (unlisted: 2 CT, 5 MR); see COPY_SERIES_UNLISTED in the audit trail."`
   k is the number of the request's warned copies. The modality totals are summed over every warning folded in, in
   the per-copy warning's format and order (ordinal sort, modalities grouped ignoring case). A later warning updates
   the summary (k and totals) instead of adding text.
6. **Recognising warnings.** The composer recognises warnings, and its own summary, only by an anchored regex over the
   whole sentence. To keep the grammar parseable, `UnlistedWarning` reduces each modality label to
   `[A-Za-z0-9 _-]`; a label that ends up empty becomes `unknown modality`. A trailing fragment that matches the start
   of the warning sentence (left by an older build's 1000-character cut) is dropped. Other text is kept as written,
   in front, except that the spaces around a removed sentence become one space (#15).
7. **Failure path.** `CloseRequestAsync` uses the same composer. The failure lead comes first, then the request's
   other text, then the warnings in full or as a summary. If it still does not fit, the summary keeps its room and the
   lead and other text are cut to the space left, ending in `…`. The cut lead is the only place a partial sentence
   may appear. The summary leaves at least 200 characters for the lead and other text, merging more modalities into
   "n other modalities" if needed (#15).
8. **Persistence.** `AppendRequestMessageAsync` reads, composes in C# and writes back in one transaction with
   `UPDLOCK`. The engine lock (one tick at a time, and only the engine writes `Message`) is the main guarantee; the
   row lock is a cheap second guard.
9. **Run.** The `/dev` run stops at an open PR. Merging waits for the owner's review and an explicit "merge".

## Behaviour

- **Job close.** `issues` is true when any request is `FAILED` or `REVIEW_REQUIRED`, **or** the job has at least one
  warned copy. Example detail: `COMPLETED=4, UNLISTED_COPIES=2`.
- **Composer.** A pure static function (no database): `(existing message, text to add or failure lead, limit 1000)` →
  message. Fully unit-testable.
- **Testability.** `CloseJobsAsync` becomes `internal`, as `CloseRequestsAsync` already is, so job-close tests can call
  it.
- Message text holds no UIDs or patient data, only counts and modalities, as now.

## Acceptance criteria

Job status (#10)
- All requests `COMPLETED` and one warned FINISHED COPY → job `COMPLETED_WITH_ISSUES`, audit `JOB_COMPLETED_WITH_ISSUES`
  with detail containing `UNLISTED_COPIES=1`.
- One copy shared by two requests and warned → `UNLISTED_COPIES=1`.
- A warned copy plus a `FAILED` request → the detail has both `FAILED=1` and `UNLISTED_COPIES=1`.
- A FINISHED RETRIEVE transfer with a non-null reason (set directly in the test) does not make the job
  `COMPLETED_WITH_ISSUES`.
- A job with no warned copies closes as before (`COMPLETED`, detail unchanged).

Request message (#11)
- Few warnings: appended unchanged (current #12 tests still pass).
- Warnings that would pass 1000 → the message is the other text, then one summary whose k and modality totals equal
  the sum over every warning added; length ≤ 1000; no partial sentence.
- After a summary, another warning updates k and the totals; there is still exactly one summary sentence.
- A modality label with `,`, `)` or `.` is cleaned in the warning, and the totals stay right.
- Other text close to 1000 characters → the summary still appears whole; only the other text is cut, ending in `…`.
- A message ending in a cut-off warning from an older build → the fragment is dropped when the next warning is
  composed.
- Failure path: the message starts with the lead, ends with the warnings or the summary, and is ≤ 1000 characters,
  even when the lead alone is longer than 1000.

Docs and gates
- Docs say that warned copies also give `COMPLETED_WITH_ISSUES` and `UNLISTED_COPIES`, and describe the summary:
  - `results.md`, `how-it-works.md` and `faq.md:130`
  - `process.md`: the state diagram, the close-out around line 301, and the tables at lines 231 and 379
  - `security.md`: the `JOB_*` rows
  - `known-limitations.md`, `architecture.md:155`, and the `operator-guide.md` message triage table
  - `triage/copy-count-false-failure.md`: close its deferred note
  - the `JobStatus` XML comment in `Repository.cs`
- No new audit event type.
- Every new test is red before the change. MimVnaRetrieval.Tests, DocsBuilder.Tests and Pester `tests/deploy` all pass
  (baseline 302 / 322 / 69, plus the new tests).

## Deferred

- A distinct request status for "completed with warnings" (decision 4).
- A `RequestSeries.Unlisted` column, which would let the summary be built from the database and close the crash gap
  where per-request appends are not retried after `MarkTerminalAsync` (user chose text parsing, 2026-12-11).
- `CancelJobWorkAsync` overwrites request messages with "Job cancelled.", which drops copy warnings on a cancelled job.
  Done in #19: the message is "Job cancelled." followed by the existing message.
- The CLI `status` line does not show `UNLISTED_COPIES`. Done in #19.
