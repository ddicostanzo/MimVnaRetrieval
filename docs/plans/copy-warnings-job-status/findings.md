# Findings: copy warnings (#10, #11)

Spec: docs/specs/2026-12-11-copy-warnings-job-status.md
Plan: docs/plans/copy-warnings-job-status/plan.json (the contract)

Summary: #10 a job with a warned copy (Kind=COPY, Status=FINISHED, FailureReason not null) closes COMPLETED_WITH_ISSUES and the JOB_* audit detail gets ', UNLISTED_COPIES=n'. #11 request-message warnings are summarised once they would pass 1000 chars, via a pure composer (task-01) used by AppendRequestMessageAsync and CloseRequestAsync's failure path (task-02).

Rules: repo is public (synthetic data only: UIDs 1.2.3.4.5.*, MRNs SYNTH*); edit C# with the Edit tool; every new test red first; XML docs on members.

## task-03

- Files changed: `src/MimVnaRetrieval/Orchestrator.cs` (CloseJobsAsync now `internal` with XML doc, counts warned copies, adds `UNLISTED_COPIES=n` only when n > 0; comment at the FINISHED-with-warning `MarkTerminalAsync` in FinishCopyAsync), `src/MimVnaRetrieval/Repository.cs` (new `CountWarnedCopiesForJobAsync(long jobId, CancellationToken ct)`; JobStatus XML comment updated), `tests/MimVnaRetrieval.Tests/OrchestratorTests.cs` (5 tests, section "Issue #10").
- Decisions: detail is built as the request counts joined by ", " then ", UNLISTED_COPIES=n" (separator omitted if there are no counts). The query uses literals `Kind = 'COPY' AND Status = 'FINISHED' AND FailureReason IS NOT NULL`, as other Transfer queries use literals.
- Gotchas: the "RETRIEVE with reason" test passes on the first red run (coverage-only); mutation (dropping the Kind filter) makes it fail with COMPLETED expected vs COMPLETED_WITH_ISSUES. CloseJobsAsync also runs result writing, wrapped in IsolateAsync, so a missing processing file does not throw in tests. Baseline was 302 MimVnaRetrieval.Tests; now 307.
- Reusable helpers in OrchestratorTests (private): `RequestWithStatusAsync(job, requestId, status)` seeds a request in any status; `FinishedTransferWithReasonAsync(job, request, kind, reason)`; `ClosedJobAsync(job)` runs CloseJobsAsync and returns (job status, latest JOB_* audit detail). task-02 appends/closes requests through other helpers (CopyingRequestAsync, SubmittedCopyAsync, RequestAsync) which already exist; none of these touch RequestMessage.cs.

## task-01

Commit ed9f011 on feat/task-01-copy-warnings (worktree U:\CodeRepository\Dominic\worktrees\task-01). Full suite: MimVnaRetrieval.Tests 350 (302 + 48 new), DocsBuilder.Tests 322.

Files: created src/MimVnaRetrieval/RequestMessage.cs and tests/MimVnaRetrieval.Tests/RequestMessageTests.cs. Orchestrator.cs and Repository.cs untouched.

API task-02 must call (`internal static class MimVnaRetrieval.RequestMessage`):
- `const int MaxLength = 1000` (pass as the limit)
- `string UnlistedWarning(int listed, int total, IEnumerable<string?> unlistedModalities)` replaces Orchestrator.UnlistedWarning (delete the private one there and call this)
- `string Append(string? existing, string warning, int limit)` for AppendRequestMessageAsync (read, compose, write back)
- `string WithFailureLead(string lead, string? existing, int limit)` for CloseRequestAsync's failure path (lead = "n of m copy transfers failed: ..." without the old message; pass the request's message as existing)

Decisions and gotchas:
- Plan criteria contain mojibake (U+00E2 U+20AC U+00A6, i.e. "â€¦") where the ellipsis is meant; implemented as the single character U+2026 per the task brief. The same applies if task-02 copies strings from plan.json.
- One warning is about 4 characters SHORTER than the summary built from it, so folding a single warning can grow the message slightly; Append only folds when the full form would pass the limit.
- A warning sentence is recognised only with whitespace/start before and whitespace/end after it. Old-format warnings whose label held ',' ')' '.' are not recognised and stay as other text.
- Fragment drop: any non-empty proper prefix of the warning grammar at the end of the text, starting at a word boundary, is dropped (even a lone "M" after a space). It is dropped on every Append/WithFailureLead, also when everything fits.
- WithFailureLead moves warnings after the other text (order: lead, other text, warnings) and keeps an existing summary as a summary (no new warning to fold).
- Append with no recognised warning in `warning` just appends text and, if too long, cuts it to limit-1 plus an ellipsis (no summary invented).
- Safety net: if the summary alone exceeds the limit (hundreds of distinct modalities), the least frequent groups merge into one "N other modalities" entry (k and the sum of counts stay right); last resort hard cut. Surrogate pairs are not split by a cut (that cut is one character shorter).
- Test project already had InternalsVisibleTo; no csproj change.

## review-group-1

Fresh-context review of `git diff 7e75b98..HEAD` (task-01, task-03). Ran RequestMessageTests, the Issue #10 OrchestratorTests and XmlDocs: 142 passed, 0 failed.

Criteria: task-01 criteria 1-11 all MET (UnlistedWarning/CleanLabel RequestMessage.cs:52-60,207-215; Append :72-80 with tests Append_* ; fold/summary :107-144; fragment :195-205 with Append_drops_a_trailing_fragment_*; 1200-char lead test Lead_cuts_lead_and_other_text_as_one_string_and_keeps_the_summary_whole; awkward-label round trip test; XML docs present). task-03 criteria 1-8 all MET (Repository.CountWarnedCopiesForJobAsync; CloseJobsAsync internal, Orchestrator.cs:704-719; five Issue #10 tests; JobStatus comment and FinishCopyAsync comment at Orchestrator.cs:289-290). Spec decisions 1-3, 5-6 implemented; 4 untouched (correct); 7-8 belong to task-02. No PHI: tests use SYNTH0001, UIDs 9.x, synthetic modalities; the log line uses JobId only.

- WARNING: fragment drop can eat legitimate other text. RequestMessage.cs:195-205 drops any trailing proper prefix of the warning that starts after whitespace, including a lone "M" or "MIM" (tested on purpose at RequestMessageTests.cs:226). Other text ending " M", " MIM" or " MIM job" (for example a reason that ends "... via MIM") loses its last word on every Append/WithFailureLead, even when everything fits. No engine string ends that way today, so not blocking. Fix: the old build's fragments only exist where SQL `LEFT(...,1000)` or `SetRequestStatusAsync` cut the message, so the text is then exactly 1000 characters; run `DropFragment` only when `text.Length == MaxLength` (or at least require the fragment to reach "MIM job history"). Adjust the fragment tests to use 1000-character messages and add a test that "Sent via MIM" + warning keeps "MIM".
- NOTE: Orchestrator.cs:314 still has the private, uncleaned `UnlistedWarning`, so RequestMessage is not yet the only owner of the warning text. That is in task-02's scope (Orchestrator is not in task-01's files); task-02 must delete it and call `RequestMessage.UnlistedWarning`, or warnings with ',' ')' '.' in a label will not be recognised.
- NOTE: OrchestratorTests.cs:331 `ORDER BY 1 DESC` orders by the selected column (Detail), not by event order. Harmless with one JOB_* event per job; fix: `ORDER BY AuditEventId DESC`.
- NOTE: RequestMessage.cs:117-118 when `room` is 0 the result starts "… "; when the cut ends on a space the result reads "word … summary". Cosmetic; fix: `Cut(other, room).TrimEnd()` and return the summary alone when the cut is empty.
- NOTE: RequestMessage.cs:138 last-resort `Cut(summary, limit)` would leave a partial, unparseable summary; unreachable at limit 1000 (the "other modalities" form is about 100 characters). Counts above 9 digits would also stop re-parsing (`[0-9]{1,9}`); unrealistic. No action needed.
- Checked, no issue: regexes are CultureInvariant, `[0-9]` ASCII, `(?<!\S)`/`(?!\S)` anchors, ordinal/OrdinalIgnoreCase comparers; every return path is <= limit (Ellipsize, Fold room arithmetic `room + 2 + summary.Length == limit`, surrogate-safe Cut); MarkTerminalAsync overwrites FailureReason, and every other FINISHED call passes null, so the warned-copy signal is clean.

## task-02

Commit: see `git log` on feat/task-02-copy-warnings (worktree U:\CodeRepository\Dominic\worktrees\task-02). Full suite: MimVnaRetrieval.Tests 357 (350 + 2 new here + 5 from task-03), DocsBuilder.Tests 322; build 0 errors (one pre-existing CS8714 warning in XmlDocs/SampleTypes.cs).

Files: `src/MimVnaRetrieval/Orchestrator.cs` (private UnlistedWarning deleted; FinishCopyAsync calls RequestMessage.UnlistedWarning; CloseRequestAsync failure path uses RequestMessage.WithFailureLead(lead, req.Message, MaxLength)), `src/MimVnaRetrieval/Repository.cs` (AppendRequestMessageAsync: SELECT Message WITH (UPDLOCK, ROWLOCK) -> RequestMessage.Append -> UPDATE, one transaction; returns without writing if the row is missing), `tests/MimVnaRetrieval.Tests/OrchestratorTests.cs` (section "Issue #11", 2 tests, helper `AttachUnlistedCopiesAsync(job, request, count)`).

Red evidence (before src change): Warnings_past_1000... failed with "Assert.Single() ... collection was empty" (no summary, SQL LEFT cut the message); the failed-request test failed with EndsWith mismatch (message cut mid-warning at 1000, no summary).

Gotchas: the helper's history lambda runs later, so it must copy the loop variable (the first run had every copy list series of the last index and 12 copies FAILED). A failed-request test seeds 12 warned copies + 1 failed, so the lead reads "1 of 13 copy transfers failed: HTTP_400". SetRequestStatusAsync still applies Truncate(...,1000) as a harmless second guard. Existing COPY_SERIES_UNLISTED tests pass unchanged.

## review-group-2

Fresh-context review of `git diff 2b9f935..HEAD` (task-02, commit 811312a). Ran OrchestratorTests + RequestMessageTests against LocalDB: 74 passed, 0 failed. Diff only adds tests to OrchestratorTests.cs; no existing test was edited.

Criteria (task-02): all MET.
1. One source of the text: private `Orchestrator.UnlistedWarning` deleted; both call sites (Orchestrator.cs:288, :308) call `RequestMessage.UnlistedWarning`. `grep` over src/tests finds no other definition (only stale bin/obj XML docs, which a rebuild replaces).
2. Repository.cs:845-856: `OpenAsync` -> `BeginTransactionAsync` -> `SELECT Message WITH (UPDLOCK, ROWLOCK)` -> `RequestMessage.Append(..., MaxLength)` -> `UPDATE` -> `CommitAsync`; both commands pass `tx` through `Cmd(..., ct, tx)` and the token. XML comment names the engine lock as the main guarantee and the row lock as the second guard.
3. `Warnings_past_1000_characters_fold_into_one_summary_of_the_warned_copies`: 12 warned copies, COMPLETED, <= 1000, one summary, k == DB count of warned copies (12).
4. Orchestrator.cs:680-684 uses `WithFailureLead(lead, req.Message, MaxLength)`; `A_failed_request_with_many_warned_copies_leads_with_the_failure_and_ends_with_one_summary` checks lead prefix, summary suffix, <= 1000, k = 12.
5. Existing COPY_SERIES_UNLISTED tests (OrchestratorTests.cs:159, :297) unchanged and green.

Spec 5, 7, 8: implemented as written. Compliance: tests use synthetic UIDs (8.x, 9.x) and no MRNs; the log line in FinishCopyAsync uses JobId/TransferId only.

Correctness checks, no issue: missing row returns before commit, so `await using` disposes the transaction (rollback, lock released). Composer output is <= 1000, well within NVARCHAR(1024). UPDLOCK on the read inside the same transaction is the right shape (a shared lock alone would let two readers deadlock on the upgrade). `req.Message` is not stale: CloseRequestsAsync reads requests after pass FinishCopyAsync has appended in the same tick, and the engine lock keeps ticks serial. The only other Message writer outside the engine path (`CancelJobWorkAsync`) overwrites the message under its own transaction and now waits on the row lock.

- WARNING (carried from review-group-1, now live): `DropFragment` runs on every `Append` and `WithFailureLead`, so it now runs in production on each warned copy and each failed request. Other text ending in " M"/" MIM"/" MIM job" loses that word even when everything fits. Fix as in review-group-1: run `DropFragment` only when the text is exactly `MaxLength` characters (the old SQL `LEFT(...,1000)` cut), and add an Append test with "Sent via MIM" that keeps "MIM". Owner decision; not blocking.
- NOTE: k counts the warnings appended to this request, not every warned copy that holds the request's series. A shared copy that warns only about another request's series is counted by the test's DB query but adds nothing to this request's message (correct per "each request hears only about its own series"). Test 3 does not cover the shared case, so the two agree there. Fix: in task-04 docs, define k as "copies that warned about this request's series".
- NOTE: Orchestrator.cs:682 `bad.Select(b => b.FailureReason).Distinct()` gives an empty " | " part when a failed copy has a null reason (behaviour that predates this change). Fix: `.Select(b => b.FailureReason ?? "no reason recorded")`.
- NOTE: no test covers the missing-row branch or the lock (the criteria do not ask for one). Optional: a one-line test that `AppendRequestMessageAsync(-1, ...)` does not throw.

## task-04

Docs only, worktree U:\CodeRepository\Dominic\worktrees\task-04 (branch feat/task-04-copy-warnings). Edited: results.md (COMPLETED and COMPLETED_WITH_ISSUES rows), how-it-works.md, faq.md, process.md (state diagram label, unlisted-series polling row, close-out requests and jobs, retry table row), security.md (JOB_COMPLETED and JOB_COMPLETED_WITH_ISSUES rows, UNLISTED_COPIES=n), known-limitations.md (copy-count section), architecture.md (Job.Status row), operator-guide.md (warning row extended, new summary-sentence row), triage/copy-count-false-failure.md (deferred note closed, pointer to #10/#11).

Decisions: k is documented as copies that warned about this request's own series (review-group-2 note); UNLISTED_COPIES=n counts copy transfers, a shared copy once, shown only when n > 0, after the request counts. Failure-path order documented as lead, other text, warnings/summary; on overflow lead and other text are cut with an ellipsis, summary kept whole. The summary sentence text is written in the docs with "n MR, ..." as the example list. No hostnames, UIDs, MRNs or MIM job IDs added. After the edits no place under docs/guide says only FAILED or REVIEW_REQUIRED.

## review-group-3

Fresh-context review of `git diff 811312a..HEAD` (task-04, docs only, commit faa28f4). Ran `--filter Docs|RequestMessage|Phi`: MimVnaRetrieval.Tests 205 passed, DocsBuilder.Tests 322 passed, 0 failed.

Criteria (task-04): all MET.
1. COMPLETED_WITH_ISSUES definitions include warned copies: results.md:49-50, how-it-works.md:46-48, faq.md:130-132, process.md:42 (diagram) and :306-311 (close-out), security.md:151-152, architecture.md:155. A grep of docs/guide finds no definition left saying only FAILED/REVIEW_REQUIRED.
2. security.md:152 says request counts, then `UNLISTED_COPIES=n` only when n > 0, copy transfers, shared copy once; :151 says JOB_COMPLETED has none. Matches Orchestrator.cs CloseJobsAsync (`detail += (detail.Length > 0 ? ", " : "") + "UNLISTED_COPIES=n"` only when `warnedCopies > 0`) and Repository.CountWarnedCopiesForJobAsync (one row per COPY transfer, FINISHED, FailureReason not null).
3. Summary sentence in process.md:231/:301-304/:384, known-limitations.md:48-52, operator-guide.md:401. The text matches `RequestMessage.Format` exactly; "once the next warning would push past 1000" matches `Append` (fold only when `combined.Length > limit` or a summary already exists, so later warnings update it). Failure path order lead, other text, warnings/summary and the cut of lead+other with "…" keeping the summary whole matches `WithFailureLead`/`Fold`.
4. triage/copy-count-false-failure.md:65-68 closes the deferred note, citing #10/#11.
5. No hostnames, destination names, MRNs, UIDs or MIM job IDs added (only placeholders n, m, k, MR).

- NOTE: process.md:231 uses k twice in one row: "(unlisted: k MR)" (series count) and "k copies list fewer series ..." (copy count). Fix: write the warning example as "(unlisted: j MR)" or the summary as "c copies ...".
- NOTE: the Append path also cuts other text with "…" when other text + summary would pass 1000 (RequestMessage.cs:115-118); known-limitations.md and operator-guide.md describe only the replacement. Rare (a COPYING request's message is normally warnings only). Optional fix: one clause in process.md:231 "any other text is cut to keep the summary whole".
- NOTE: known-limitations.md:52 is a 164-char source line (the edit did not rewrap). Cosmetic; rewrap at ~120 like the surrounding text.
- NOTE: the summary reads "1 copies ..." when k is 1 (one long warning folded next to long other text). Docs quote the code, so they agree; a code fix would be owner review scope.

## review-integration

Thin pass over `git diff 7e75b98..HEAD`. OrchestratorTests 26/26 passed against LocalDB (plus the run above).

Seams checked, no issue:
- RequestMessage API: Orchestrator uses `UnlistedWarning` (Orchestrator.cs:308) and `WithFailureLead(lead, req.Message, MaxLength)` (:683-684); Repository.AppendRequestMessageAsync uses `Append(..., MaxLength)` inside the UPDLOCK transaction (Repository.cs:845-856). No other writer composes warning text.
- Job-close signal vs warning write: the only FINISHED write with a non-null reason is FinishCopyAsync (Orchestrator.cs:291); the others (:210, :261, :278) pass null. The reason is written with the transfer's terminal state, before the audit and the request appends, so CloseJobsAsync sees the warned copy even if the engine stops before the appends finish. That case would close the job COMPLETED_WITH_ISSUES with UNLISTED_COPIES=n while a request's message lacks its warning; the COPY_SERIES_UNLISTED audit event is also written after the mark, so it could be missing too. Pre-existing ordering, needs a crash mid-tick; NOTE only.
- Docs vs code across tasks: the JobStatus XML comment (Repository.cs:10-16), CloseJobsAsync XML doc and the guide pages say the same thing; the request stays COMPLETED (CloseRequestAsync counts only non-FINISHED copies as bad).

Earlier deferred items, still standing (not re-reported): review-group-1/2 WARNING DropFragment on every Append/WithFailureLead (RequestMessage.cs:195-205, unchanged); NOTE OrchestratorTests `ORDER BY 1 DESC` (now OrchestratorTests.cs:404); NOTE Fold "… " leading/space cosmetics (RequestMessage.cs:117-118); NOTE null FailureReason gives an empty " | " part (Orchestrator.cs:682); NOTE no missing-row test. The review-group-2 note on defining k is resolved by task-04 (docs define k as copies that warned about the request's own series).

No BLOCKING findings. Reminder: task-01/02/03 change matching/message code under src/, so the PR needs owner review before merge (AGENTS.md).
