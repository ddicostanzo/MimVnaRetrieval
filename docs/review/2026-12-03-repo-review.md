# MimVnaRetrieval — full repository review (2026-12-03)

**Reviewed at:** `a94acf3` (Retarget to .NET 10, add solution, fix High review findings)
**Method:** four parallel read-only reviewers (runtime pipeline; data layer + schema; input/security/config/deploy; documentation), each instructed to skip items already in `2026-12-03-code-review.md` unless still open. Findings marked ✔ were independently re-verified against the code before this write-up.
**Build:** `dotnet build` — 0 warnings, 0 errors (Nullable enabled).

Prior review status: H1, H2, H3 confirmed fixed in HEAD (H3 with gaps — see R1, R2). Still open from the prior review: M4, M6, M7, M9, L1, L2, L4, L5, L6, L7.

No SQL-injection exposure: all SQL is constant text with Dapper parameters; all connections/transactions/readers are disposed via `await using`. `docs/api/assistant.html` is the Redoc rendering of `assistant.yaml` and is in sync.

---

## Top five (fix first)

> **Status:** R1-R5 fixed in commit `74eaf86`, with tests. See `docs/triage/` for the root-cause notes.
> The follow-up pass (branch `fix/repo-review-remaining`) fixed the Medium, Low, performance and documentation
> items below, and closed the R1/R5 gaps, except those listed under "Still open".

### R1 ✔ Double-submit still possible — transfer state transitions are not compare-and-swap
`Repository.cs` `BeginSubmitAsync` updates `WHERE TransferId = @transferId` with no `Status` predicate. The single-instance lock is verified once per cycle (`Orchestrator.cs`), but a cycle can spend up to `HttpTimeoutSeconds` (240 s) per POST. If instance A's lock session drops mid-tick and B acquires the lock, both hold the same PENDING list and both `BeginSubmit` + POST. Same gap lets a cancel that lands between `GetDuePending` and submit be overwritten. `MarkSubmitted`, `Requeue`, `MarkTerminal` are equally unguarded.
**Fix:** `AND Status = 'PENDING'` (and job not cancel-requested) on `BeginSubmit`, return rows-affected, skip the POST on 0; guard the other transitions on their expected source states.

### R2 ✔ `SingleInstanceGuard` leaks the new connection when acquisition fails
In `TryAcquireAsync`, the freshly opened local `cn` is disposed only on the `rc < 0` path. A `SqlException` from `sp_getapplock` disposes `_cn` (null at that point) but not `cn`; cancellation or any other exception skips cleanup entirely. Pooling is off, so the orphaned session lives until GC — and if the server granted the lock before the client-side failure, this instance's own orphan holds it and the instance idles indefinitely.
**Fix:** try/finally that disposes `cn` unless ownership transferred to `_cn`.

### R3 ✔ Original job file (with MRNs) is moved into the submitter-readable `Completed` folder
`ResultWriter` moves `job.ProcessingFilePath` into `CompletedPath`. `install-service.ps1` grants the whole submitter group `RX` on `Completed`. The result CSVs are deliberately MRN-free ("join on request_id"), but the source `.mimjob` carries every MRN, so any submitter can read every other submitter's patient list. Extends prior M7.
**Fix:** archive the original to a service-only folder (`ArchivePath`), never to `Completed`.

### R4 ✔ Deploy script can leave PHI folders unprotected and report success
- `-DataRoot` is locked down by `icacls`, but the service reads the hard-coded `D:\MimVnaRetrieval\...` paths in `appsettings.json`; the service then `Directory.CreateDirectory`s its folders with inherited (usually broad) ACLs.
- `icacls`/`sc.exe` are native commands: `$ErrorActionPreference='Stop'` does not catch their failures and `$LASTEXITCODE` is never checked. A typo in `-ServiceAccount`/`-SubmitterGroup` leaves inherited ACLs and still prints "Installed."
- `New-EventLog` does not exist in PowerShell 7 — the script dies half-way when run under `pwsh`.
**Fix:** write the paths (and token path) into `appsettings.json`; check `$LASTEXITCODE` after each native call; resolve accounts up front; use `[Diagnostics.EventLog]::CreateEventSource`. Keep the file ASCII so it parses under PS 5.1.

### R5 ✔ One malformed `reference_date` blocks all intake
`JobFile` only rejects future dates. `0225-03-01` (a spreadsheet typo) parses; then either `DateTime.AddDays(-window)` throws (`0001-01-0x`) or Dapper's `DateTime`→SQL `datetime` parameter overflows (< 1753). `IntakeWorker.IngestProcessingAsync` has no per-file try/catch (prior L4), so the exception ends the loop: the file stays in Processing, is retried every poll, and every file sorted after it is blocked.
**Fix:** lower-bound the date (year ≥ 1900) in the parser; isolate each file in intake so one failure is logged/rejected without stopping the rest.

---

## Decisions (2026-12-04, project owner)

- **Selection, changed (branch `fix/selection-decisions`):** a missing Patient ID is treated like a mismatch
  (request to review, reason `MISSING_PATIENT_ID`); MRN letter case is ignored everywhere (planning now groups
  case-insensitively, as matching already did); any eligible series without a Study Instance UID sends the request
  to review (`REVIEW_NO_STUDY_UID`) instead of merging same-day studies.
- **Inbox ACL, accepted:** submitters can overwrite another submitter's file during the stability window. Accepted
  risk; revisit if the submitter group grows beyond a small trusted team.
- **Cancel results (M-h), kept:** results are written without waiting for in-flight transfers. If this causes
  problems, file a hardening item to wait for in-flight transfers before writing results.
- **Cancel authorization (prior M6), kept:** anyone with the SQL rights can cancel any job; who cancelled is audited.
- **Receiver AE event rules (README §7.2), resolved:** the rules on `MIM-RECEIVER` fire only on simulation series
  whose description carries a number such as `1.1`; diagnostic imaging doesn't trigger them. Keep `MIM-RECEIVER`.
- **Clinical retention (README §7.3), resolved:** MIM Clinical's regular purge removes copied studies.
  Limit the rights to operators.

## Still open after the follow-up pass

Larger changes not made yet:

- **Performance:** `CreateJobAsync` and the per-series inserts still do one round trip per row (TVP/`SqlBulkCopy`);
  `IsProcessingFileRegisteredAsync` per file per poll (now indexed); `FitsAsync` JSON per candidate; the
  `IsMimJobIdKnownAsync` `LIKE` scan.
- **Mim:** 409 without a MIM code is still `Rejected`.
- **Deploy:** stale publish files are not removed on upgrade.
- **Code quality:** duplicated status literals, `SELECT *` into partial records, missing XML docs, `TreatWarningsAsErrors`,
  `Microsoft.Data.SqlClient` 6.x.

## Medium

| # | Area | Finding | Suggested fix |
|---|---|---|---|
| M-a | Mim/Orchestrator | Token file missing/corrupt during **polling** throws `FileNotFound`/`Cryptographic` exceptions that `IsTransient` doesn't classify; every tick aborts at the poll step (selection, close-out and results stall). The H2 breaker only covers submit. | Wrap token failures in a typed exception treated as transient/pausing. |
| M-b | Mim/Orchestrator | `JsonException` from an unexpected 200 body (proxy/login HTML, schema drift) escapes `GetAsync`; no per-transfer try/catch, so one bad record wedges every tick. | Map to `MimApiException("BAD_JSON")`; per-transfer try/catch in polling. |
| M-c | Orchestrator | Reconciliation requires exactly one fitting MIM job, but one POST can return several `jobIds`. An uncertain multi-job POST is held off and FAILED after the stall limit though data arrived. | Adopt all fitting jobs when each fits only this transfer. |
| M-d | Repository/schema | `MimJobId VARCHAR(64)` / `AdditionalMimJobIds VARCHAR(1024)` take MIM's IDs unchecked; a large fan-out overflows **after** MIM accepted the POST, leaving the row UNKNOWN → eventually FAILED. | `VARCHAR(MAX)` or child table (prior M9); validate ID length. |
| M-e | Repository | Dapper sends strings as `nvarchar(4000)` against `varchar`/`char` key columns (`Status`, `Kind`, `SourceFileSha256`, `MimJobId`, `SeriesInstanceUid`) — implicit conversion can turn seeks into scans under SQL_* collations. | `DbString { IsAnsi = true }` or switch columns to `nvarchar`; one convention. |
| M-f | Options | No options validation: `MaxConcurrentRetrievals=0` → jobs never run; `FilePollSeconds=0` busy-loops; `HttpTimeoutSeconds > RequestTimeoutSeconds` unenforced (prior L7). | `AddOptions<>().Validate(...).ValidateOnStart()`. |
| M-g | Cli/IntakeWorker | CLI `validate` reads with BOM detection; the service decodes as lenient UTF-8. UTF-16 files validate in CLI but are rejected by the service; ANSI accents silently become U+FFFD and never match. | Shared strict decoder that rejects UTF-16 and invalid UTF-8 with "save as UTF-8". |
| M-h | Repository/Docs | Cancel marks the job CANCELLED immediately and results are written next tick while already-submitted MIM transfers keep running; results won't reflect what lands. Undocumented. | Document, or wait for in-flight transfers before writing results. |
| M-i | Repository | `UX_Transfer_MimJobId` collision in `MarkSubmittedAsync` is unhandled; row stays UNKNOWN with no clear error. | Catch 2601 and audit `MIM_JOB_ID_CONFLICT`. |

## Low

- **Mim:** 408/429/409-without-code are classed `Rejected` (permanent). Map 408→Uncertain, 429/409→requeue with backoff.
- **Orchestrator:** shutdown cancels an in-flight POST (stopping token), deliberately creating an UNKNOWN row and a ≥10 min reconcile delay. POST with `CancellationToken.None`; raise `HostOptions.ShutdownTimeout`.
- **Orchestrator:** terminal MIM jobs with an empty series list count as "possible" forever during reconciliation.
- **Orchestrator:** the NotSent circuit breaker only pauses until the next tick (and the COPY pass in the same tick hits it again). Keep a `_submitPausedUntil`.
- **Orchestrator:** results-write loop catches only `IOException`; an `UnauthorizedAccessException` blocks results for all later jobs.
- **IntakeWorker:** `Directory.CreateDirectory` at startup outside any try stops the host; `ScanInbox` catches only `IOException`; no size cap before `ReadAllBytesAsync` (prior L4).
- **JobFile:** `#MIM` directive prefix is case-sensitive — `#mim --window-days=30` is silently a comment. Excel's trailing `,,,,` rows reject the file. Inline `# comment` after `--exclude-series` becomes an exclusion term. `SplitCsv` treats a mid-field quote as a quoted-field start.
- **SelectionEngine:** blank `PatientId` counts as an identity match; MRN grouping is `Ordinal` while matching is `OrdinalIgnoreCase`; studies with no UID on the same date merge.
- **Deploy:** re-run doesn't apply a changed `-ServiceAccount`; stale publish files never removed; delayed-auto vs Automatic start differs by path; literal `Administrators` fails on localized Windows; submitter `(OI)(CI)W` on Inbox allows overwriting another submitter's file inside the stability window.
- **Cli:** `protect-token` accepts control characters from arrow/Tab/Esc; `cancel` has no authorization or audit of who cancelled (prior M6).
- **ResultWriter:** CSVs not written atomically; formula-injection prefix set is only `=+-@` (prior L1).
- **Program:** certificate pin still SHA-1 (prior L2).
- **Schema:** not idempotent (`CREATE SCHEMA` fails on re-run); transaction spans `GO` batches; no version table; no `CHECK` constraints on status columns.
- **Examples:** `examples/brain-mri-pilot.mimjob` uses a real staff username for `--owner` — replace with a placeholder.

## Performance

- `CreateJobAsync` does one INSERT per request and per link inside a single transaction (>4,000 round trips for a 2,000-row file while holding locks); `SaveRetrievedSeriesAsync`/`SaveSelectionAsync` are per-series. Use TVP/`SqlBulkCopy` or set-based `INSERT … SELECT … WHERE NOT EXISTS`.
- `GetTransfersByStatusAsync` filters on `Status` alone (twice per tick) but `IX_Transfer_KindStatus` leads with `Kind`. Add `IX_Transfer_Status (Status) INCLUDE (Kind, JobId, NextAttemptAt)`; make `IX_Transfer_Job (JobId, Status)`.
- `IsProcessingFileRegisteredAsync` runs once per Processing file every poll for the life of each job (no index on `ProcessingFilePath`). Load registered paths once per cycle.
- `FitsAsync` deserializes `SourceLocationJson` per candidate × transfer; `SeriesFields.Get` scans linearly — build case-insensitive dictionaries.
- `IsMimJobIdKnownAsync` `LIKE` scan (prior M9) and unescaped `LIKE` wildcards.

## Code quality

- Status literals duplicated in SQL text and C# constants (`JobStatus`/`TransferStatus`/`RequestStatus`); the terminal-status `NOT IN` list duplicates `TransferStatus.Terminal`.
- `SELECT *` mapped into partial records in several queries — list columns.
- `MimFailed`/`AllMimStatuses` strings duplicated.
- Orchestrator class summary still describes "always resubmit" reconciliation (pre-H1).
- Most public members of `Repository`, `LocationResolver`, `MimAssistantClient` lack XML docs; existing comments are accurate.
- Consider `TreatWarningsAsErrors`; `Microsoft.Data.SqlClient` 5.2.2 → 6.x.
- No test project exists.

## Documentation

**High**
1. README §7.4 (reconciliation) is stale after H1: code now requires every listed series to fit, a new MIM job ID, and no other UNKNOWN transfer fitting; otherwise it holds off and FAILs with "unattributed MIM job(s)…". Add that message to §9 troubleshooting.
2. Single-instance lock (H3) is undocumented — second instance idles and logs "Another MimVnaRetrieval instance holds the engine lock".
3. Cancel semantics (see M-h) are incomplete in the README.
4. §5 install omits: updating `appsettings.json` paths/`MimApi:TokenFile` when `-DataRoot` changes; creating the Inbox share; SQL rights operators need for `status`/`cancel`; "Log on as a service" for gMSA too.

**Medium**
5. Settings table documents 7 of ~30 keys; missing retry/stall, limits, poll timings, paths, `MimApi:*`, and the allow-lists (empty → every job rejected). "Default" column shows appsettings values, not code defaults.
6. Retry/error handling undocumented (auth pause w/o consuming an attempt, NO_SERIES retry, rejected = never retried, short copy = FAILED).
7. Selection reason codes incomplete (`NO_STUDY_DATE`, `PATIENT_ID_MISMATCH`, `HELD_PATIENT_ID_MISMATCH`, `REVIEW_MULTIPLE_STUDIES`, `NOT_CLOSEST_STUDY`, `SELECTED`).
8. Intake flow is described as "moves to Processing or Rejected"; actually every file goes to Processing (timestamp-prefixed) first, then may go to Rejected.
9. `status` with no job ID lists only VALIDATED/RUNNING jobs; those statuses are missing from the README list.
10. `docs/review/2026-12-03-high-findings.patch` duplicates commit `a94acf3`, can't be applied (diffs against an absent `original/` tree), omits the JSON change, and the review doc still says "applied in the working tree". Remove it and reference the commit.

**Low**
11. Result file names are zero-padded (`{jobId:D6}_…`).
12. Field length limits, alternate `--modalities` separators, quoted directive values, case-sensitive `#MIM` are undocumented.
13. Build prerequisites (.NET 10 SDK pinned by `global.json`, the `.sln`, `SelfContained=false`).
14. `help`/`-h`/`--help` unlisted; unknown arguments start the service host.
15. install-service.ps1 `.NOTES` order differs from README §5; restart policy undocumented; upgrade keeps old `appsettings.json` so new keys don't appear; submitters can't see their own dropped files.
16. "0 to 90" window limit is really `MaxWindowDays`.
17. `docs/api/*` isn't referenced from the README — note it is the vendor MIM Assistant spec, not this service's API.
