# MimVnaRetrieval: Code Review and Process Evaluation

Date: 3 Dec 2026. Scope: `src/MimVnaRetrieval` (now targeting .NET 10), `sql/`, `deploy/`, README, and the
VNA → MIM → research-list workflow. No PHI appears in this document.

## Build status

| Check | Result |
|---|---|
| `dotnet build` (net8.0-windows, original) | Succeeded: 0 warnings, 0 errors |
| `dotnet build` (net10.0-windows, after retarget and patches) | Succeeded: 0 warnings, 0 errors |
| `dotnet list package --vulnerable --include-transitive` | No vulnerable packages |
| Runtime probe (scratch harness) | `@type` is serialized first at every nesting level. `MimTime.Format` gives `2026-12-03T11:18:00.000-0500`. The sample job parses. Overlapping windows merge correctly. MOVE from Clinical is refused. |

Answers to the §6 compile questions:
- **Top-level statements followed by a block namespace:** valid.
- **Dapper value tuples:** Dapper maps them by position, so `(string Status, int N)` works.
- **`record ... with`:** valid. The new record shares the same `RequestIds` list instance, which is what the merge needs.
- **`JsonPropertyOrder(-10)` on `List<object>`:** works, because System.Text.Json serializes `object` elements by their runtime type.
- **`ProtectedData` on `-windows`:** fine.
- **`DATE` ↔ `DateTime`:** round-trips with `Kind=Unspecified`, and no time-zone shift occurs.
- **`DATETIMEOFFSET` arithmetic:** correct, because the offsets are carried.
- **`+` in `updated-since`:** `Uri.EscapeDataString` encodes it as `%2B`, so it is not decoded as a space.

## 1. Executive summary

**The service is fit for a supervised pilot once the gates in §4 "Before pilot" are met.** The code compiles cleanly. The state machine is well structured: all state is in SQL, the row is marked UNKNOWN before the POST, and nothing is resent blindly. PHI handling is above average for internal tools.

Four High defects were found, and all four are patched in the working tree:
1. Reconciliation could adopt another transfer's MIM job.
2. An expired or missing token permanently failed the whole queue.
3. Nothing prevented two instances from double-submitting.
4. MOVE could delete clinical series.

The larger risks are process risks, not code risks:
- Retrievals land in the **Clinical** list.
- They may trigger existing event rules on the receiver AE. Prior Fetching could amplify VNA load.
- No one owns retention of the staged data.
- Verification of what was actually copied rests on job-history fields that testing has already shown to be partly unreliable.

These must be closed with the MIM administrator before real cohorts run.

## 2. Findings

Severity: **High** (patched) / **Medium** / **Low**. No Blocker-level code defect was found. The Blocker-level items are process gates (§4).

| # | Sev | File / member | Issue | Recommended fix |
|---|---|---|---|---|
| H1 | High | `Orchestrator.FindMatchingMimJobAsync` | A RETRIEVE match checked patient and source AE, plus "no series date outside the window". A job with an **empty** series list (WAITING/RUNNING) passed vacuously, and **modality was never compared**. Two UNKNOWN transfers for one MRN (MR and CT, or adjacent windows) could adopt each other's job. The other request would then select from the wrong data, or report NO_MATCH, with no error raised. COPY matched on *any* overlapping UID. | **Patched.** A job is adopted only if *every* listed series fits: patient, source AE, **modality**, and date in the window (copy: UIDs ⊆ expected). It must also be the only fitting candidate, and no other UNKNOWN transfer can fit it. Jobs that cannot be attributed yet hold off resubmission instead of being adopted or resent. After the stall limit, the transfer goes to FAILED for manual review. The skew tolerance is now 5 min. |
| H2 | High | `MimAssistantClient.TransferAsync`, `Orchestrator.SubmitPendingAsync` | 401/403 fell through to `Rejected`, which marks the transfer FAILED permanently. Bearer tokens expire (minimum 1 day). On expiry, every queued transfer is failed one after another, and the job closes `COMPLETED_WITH_ISSUES`. A missing or corrupt token threw after `BeginSubmit`, which burned attempts. | **Patched.** New `TransferOutcome.NotSent` covers token unavailable and 401/403. The row is reverted to PENDING without consuming an attempt (`Repository.RevertSubmitAsync`). Submissions pause until the next tick, with an error logged. |
| H3 | High | `Program.cs` / hosting | No single-instance protection. Two hosts on one database would both submit the same PENDING transfer, which defeats the UNKNOWN-before-POST design. Examples: a migration, a DR server, or a test install pointed at the production DB. | **Patched.** New `SingleInstanceGuard`: a session-scoped `sp_getapplock` held on a dedicated non-pooled connection. Both workers check it at the start of every cycle and stay idle if they don't hold it. No extra grants are needed. |
| H4 | High | `JobFileParser.BuildDefinition` | `--final-op=MOVE` from **Clinical** deletes the staging copy. If a series already existed in Clinical for patient care, which is likely for recent MR, MOVE would remove the clinical copy. The API cannot tell pre-existing series from newly retrieved ones. Only the `AllowMoveFromStaging` config flag stood in the way. | **Patched.** New `ClinicalStagingLists` setting (default `Clinical`). MOVE from those lists is always refused. Recommendation: remove MOVE entirely unless a dedicated, research-only staging list exists. |
| M1 | Med | `PollSubmittedAsync` stall branch | A stall makes the transfer FAILED (terminal), and polling stops while the MIM job may still be running. The request reports FAILED even though the data arrives. A later request in the same job can queue a **second copy** of the same UID, because `GetQueuedCopyUids` excludes FAILED. | Add a non-terminal `STALLED` status. Keep polling at a slower interval and raise an operator alert. Only an operator or a final MIM status closes it. |
| M2 | Med | `PollSubmittedAsync` copy branch | A copy that reports fewer series than expected is marked FAILED. Given finding #8, the copy's job-history fields are not proven reliable, so false failures are possible. | Until verified, record `FINISHED_UNVERIFIED` with a warning, not FAILED. Use `equalityHash` (M11) to verify. |
| M3 | Med | `PollSubmittedAsync` | MIM statuses `UNKNOWN` and `SHUTDOWN` (Assistant restarted mid-job) are not handled, so the transfer waits for the full stall timeout (240 min). | Treat them as interrupted. Call `POST /retry/{job-id}` once (it is in the spec, so no new submission is needed) and track the new job ID. Fail if that does not work. |
| M4 | Med | `Repository.CancelJobWorkAsync`, `ResultWriter` | Cancelling sets the job to `CANCELLED` immediately. Results are then written while submitted transfers are still running, and are never refreshed. An UNKNOWN transfer later requeued to PENDING is orphaned: it is never submitted and never closed. | Use an intermediate `CANCELLING` status until active transfers drain, then write results. In `RequeueAsync`, if the job's `CancelRequested` is set, cancel the transfer instead. |
| M5 | Med | `MimAssistantClient.GetAsync` → `MimApiException` | The exception message embeds up to 500 characters of the response body. `LogWarning(ex, …)` writes it to the Windows event log, which is often forwarded to SIEMs. Error bodies may echo filter values, including the MRN. File names are also logged, and users may put MRNs in them. | Log only the status and the machine-parsable code. Keep bodies in `mvr.AuditEvent`. Log job IDs instead of file names. |
| M6 | Med | `IntakeWorker`, `Cli.CancelAsync` | `--owner` is free text that the submitter writes about themselves. Cancel does not record who cancelled. The audit trail therefore cannot prove who ran or stopped a job. | At intake, record the file's NTFS owner (`FileInfo.GetAccessControl().GetOwner(typeof(NTAccount))`). Record `Environment.UserName` on cancel and on any CLI write. |
| M7 | Med | `deploy/install-service.ps1` | The whole submitter group can read `Completed` and `Rejected`, so study A can read study B's UIDs, dates and comments. | Use a per-protocol subfolder under `Completed`, ACL'd to that study's group. Alternatively, write results with an ACL limited to the file owner captured in M6. |
| M8 | Med | `ReconcileUnknownAsync` | Every tick with an UNKNOWN row makes 9 `/recent-activity` calls, including the noisy `REJECTED` and `STUDY_ARCHIVE_WAIT`. | Drop `REJECTED` and `STUDY_ARCHIVE_WAIT` for API-transfer rules, after confirming with MIM that an ad hoc transfer can never be REJECTED. Use `updated-since` = last poll, not the oldest UNKNOWN. |
| M9 | Med | `Repository.IsMimJobIdKnownAsync` | `LIKE '%,id,%'` cannot use an index, so it scans `Transfer`. It runs once per candidate per UNKNOWN transfer, giving N×M round trips. It is correct (the delimiters prevent prefix matches) but scales poorly. | Add a child table `mvr.TransferMimJob(MimJobId PK, TransferId FK)`, and drop `AdditionalMimJobIds`. Load all known IDs once per reconcile pass. |
| M10 | Med | `BeginSubmitAsync` vs MIM `receivedTime` | `SubmittedAt` comes from the SQL Server clock, `DateTimeOffset.Now` from the service host, and `receivedTime` from the MIM server. Skew can make a real job look too old. | Pass the service's timestamp into `BeginSubmitAsync`. Monitor NTP on all three hosts. The tolerance is now 5 min (H1). |
| M11 | Med | `ToSeriesRecord`, `mvr.RetrievedSeries` | `equalityHash`, which per the spec is a hash over every SOPInstanceUID in the series, is discarded. It is the only completeness signal the API provides. | Store it, then compare the retrieval's hash with the copy job's hash for each UID (§3, Q3). |
| M12 | Med | `install-service.ps1` | `sc.exe create … obj= gMSA$` does not grant *Log on as a service*. The script also never runs `Test-ADServiceAccount`. | Grant SeServiceLogonRight (by GPO or `ntrights`), or document the step. Check the gMSA before creating the service. |
| L1 | Low | `ResultWriter.Csv` | Formula-injection prefixing misses a leading TAB and CR (OWASP list). | Add `\t` and `\r` to the trigger set. |
| L2 | Low | `ServiceSetup` certificate callback | The pin compares the SHA-1 thumbprint. | Compare `GetCertHashString(HashAlgorithmName.SHA256)`. Keep chain validation first, as now. |
| L3 | Low | `TokenStore.Save` | The write is not atomic, so the service can read a half-written file during rotation. H2 now makes that harmless (NotSent). | Write to a temp file, then `File.Replace`. |
| L4 | Low | `IntakeWorker.IngestProcessingAsync` | One file that throws (for example, a failed move in `Reject`) aborts the cycle for every later file. There is no size cap before `ReadAllBytes`. | Wrap each file in try/catch and quarantine after N failures. Reject files over about 5 MB before reading them. |
| L5 | Low | `JobFileParser` | Leading zeros that Excel stripped cannot be detected: `1234` is a valid MRN. A UTF-16 file (Excel "Unicode Text") gives a confusing format-line error. | Add a server setting `MrnPattern` (e.g. an exact digit count). Detect a UTF-16 BOM and report "save as UTF-8 CSV". |
| L6 | Low | `GetDuePendingTransfersAsync` | `ORDER BY JobId`, so a 2,000-row job blocks later small jobs for days. | Round-robin across jobs, or order by the per-job oldest due time. |
| L7 | Low | Options | With `MaxWindowDays`=90, a single window spans 181 days, which exceeds `MaxMergedWindowDays`=120. The README's "capped at 120 days" is then untrue. | Validate `2*MaxWindowDays+1 ≤ MaxMergedWindowDays` at startup, or lower `MaxWindowDays` to 59. |
| L8 | Low | `SelectionEngine.Select` | `NO_STUDY_DATE` series are recorded against every request that shares a merged retrieval. | Record them once, against the request whose window contains the retrieval midpoint, or accept the duplicates and document them. |
| L9 | Low | `RunSelectionAsync` | A failed retrieval for one modality fails the whole request, even when the other modality succeeded. | Optionally proceed with the series that are available and mark the request `PARTIAL`. |
| — | Info | `Repository` connections | A new connection per call is fine: ADO.NET pooling makes these cheap, and the volume is tens of calls per 30 s. Batching is not needed now. | Revisit if ticks exceed a few seconds. |

## 3. Process evaluation

### Q1. The two-hop route (VNA → Clinical → research list)
Staging into Clinical has three costs:
1. **Clinical-list pollution.** Every series in the ±window, including unselected ones and old studies, becomes visible to clinical users and clinical workflows.
2. **Unowned retention.** With COPY, the staged data stays in Clinical indefinitely.
3. **Unrecoverable cleanup.** Cleanup cannot be automated safely, because the API cannot tell retrieved series from ones that were already present. This is why MOVE is now blocked (H4).

Options, in order of preference:
- **A dedicated research receiver.** Configure a second MIM DICOM receiver AE, for example `MIM-RESEARCH`, that files straight into a research staging list and has no event rules. MIM stays the only AE that queries and retrieves. However, the VNA must know the C-MOVE destination, so the **VNA team must add it as a move destination**. Get a governance ruling on whether that counts as "registering a new AE". It is a new *destination*, not a new *querying* AE.
- **Routing on the existing receiver.** Ask the MIM admin whether the existing receiver can route by called AE title or by calling AE plus a marker to a different list. If so, no VNA change is needed.
- **`POST /run` with a purpose-built rule.** This only helps if MIM Support confirms a rule action can retrieve from the VNA directly into an RPL. The "incompatible" error suggests the same limit applies. Ask (see Q7) rather than build.
- **Staying with Clinical.** If Clinical remains the staging list, the MIM admin and the PI must agree a written retention and cleanup procedure.

### Q2. Side effects on the receiver AE
This is the largest unknown.
- **Prior Fetching** reacting to retrieved data could start *further* VNA retrievals. That breaks the 1-retrieval load limit without the service's knowledge.
- **ProtegeAI and fusion workflows** may create derived objects, such as RT structure sets, on research patients in the clinical list.

Assessment:
1. Export the rule list (`GET /rules`) and review the trigger filters with the MIM admin.
2. Run one retrieval for a test patient. Then query `/recent-activity` for non-API jobs with the same PatientID within ±30 min.

Mitigation:
- Add rule filters that exclude calling AE `OSU_RAD` or StudyDate older than N days.
- Or use the dedicated receiver (Q1).
- **Code suggestion:** after each FINISHED retrieval, query `/recent-activity` for non-API rule jobs on that PatientID and audit them as `SIDE_EFFECT_DETECTED`. This gives continuous monitoring.

### Q3. Verification
Job-history `series[]` is reasonable evidence of what a *retrieval* archived. For *copies*, finding #8 shows the destination field is wrong, and the copy's series list is unproven. Feasible through this API:
- Use **`equalityHash`**, a hash over all SOPInstanceUIDs. Store it at retrieval (M11). If the copy job's history reports the same hash for each UID, the full instance set was copied. Confirm in the pilot whether copy history carries it.
- Run a **NO_SERIES existence probe** (`/transfer` from the destination list filtered on the UID) only on a disposable list. It has side effects if the series exists, so do not use it in production.
- **Manual spot check:** during the pilot, compare series and instance counts in the MIM client against `series.csv` for about 10% of requests. Record the result in the audit log.

### Q4. Select after retrieval vs before
This is acceptable, because there is no query-only endpoint. Narrow the retrieval where possible:
- When a row supplies `study_description_contains`, add a `StudyDescription CONTAINS` filter to the VNA query. Test first whether MIM turns it into a C-FIND wildcard or filters after the query.
- Series-level `NOT` filters probably filter after the query. Test before relying on them.

Every series excluded at the VNA is one less unneeded copy in Clinical.

### Q5. Throughput
The observed rate is about 8.5 min per window (about 15 s per series), and NO_SERIES returns almost immediately.
- 300 reference dates, about 250 retrievals after merging: about **35 h** serially.
- 1,000 dates: about **5 days**.

Proposal for the VNA team:
- **2 concurrent retrievals off-hours** (e.g. 19:00–06:00) and **1 during the day**, for a first cohort of about 300 dates in 2–3 nights.
- Add a `RetrievalSchedule` setting so submissions happen only inside the agreed windows.
- Measure the VNA's response, including deep-archive recalls, before going higher.

### Q6. Governance
- Require `--protocol` and check it against a server-side allow-list of approved protocols. The list can carry the PI, an expiry date and permitted destinations.
- Derive the submitter from NTFS ownership (M6).
- Copies to research lists are **identified** PHI. Confirm the IRB covers identified imaging, or plan de-identification downstream.
- Name owners for each data store:
  - staged data in Clinical: MIM admin and PI
  - research list: PI
  - `mvr` tables and result files: department IT

  Each needs a written retention period.
- Add an audit row for every CLI write action (cancel), including who ran it.

### Q7. Vendor dependency
Escalate to MIM Support:
- BOM causing `NO_PAYLOAD` (#1)
- `Request-Timeout` units (#2)
- whether `FORWARD_TIME_OUT` can still create a job (#3), and why a UID-only VNA query times out (#4)
- the VNA → RPL "incompatible" error (#5)
- the wrong `destinationIdentifier` in job history (#8)
- `uniqueId`+`type` RPL identifiers returning NO_SERIES (#9)
- requests for an idempotency key on `/transfer`, a cancel endpoint, and a query-only search endpoint

Guard against changes in future MIM versions with a **contract test suite**. Run it on every MIM upgrade against a test patient and a disposable list. Each test asserts one documented behaviour: BOM rejection, timeout units, NO_SERIES timing, history shape including `series[]` and `equalityHash`, and the RPL identifier forms. Use `GET /flags` as a cheap tripwire: diff it after each upgrade.

**Test strategy:**
1. **Unit tests (xUnit):** `JobFileParser` (Excel artifacts, BOM, UTF-16, duplicates), `WindowPlanner`, `SelectionEngine` (ties, mismatches, filters), `MimTime`, and `FitsAsync` matching.
2. **Client tests:** a fake `HttpMessageHandler` covering 401, FORWARD_TIME_OUT, NO_SERIES, and malformed JSON.
3. **Orchestrator integration tests:** SQL Server in Testcontainers or LocalDB, plus a **mock MIM API**. Use WireMock.Net, or a small ASP.NET Core TestServer that implements the spec endpoints with scripted scenarios: a crash between POST and mark, a job that appears late in `/recent-activity`, stalled jobs, and multiple job IDs.
4. **Refactor for testability:** put `Repository` and `MimAssistantClient` behind interfaces, and inject a `TimeProvider` so stall and grace timing is deterministic.

## 4. Prioritized actions

**Before pilot (gates)**
1. ✅ H1–H4 fixed in commit `a94acf3`.
2. Have the MIM admin review the event rules on `MIM-RECEIVER` and Clinical, then run one test retrieval and check for side-effect jobs (Q2).
3. Confirm that data from OSU_RAD → `MIM-RECEIVER` lands in Clinical (finding #6).
4. Agree retention and cleanup ownership for staged data in Clinical, in writing.
5. Make `--protocol` required. Pilot only with an IRB-approved, identified-data protocol.
6. Test reconciliation deliberately: kill the service mid-POST on a test patient and a disposable list.
7. Write unit tests for the parser, planner, selection and matcher.
8. Fix M5 (MRNs in the event log) and M6 (submitter identity).

**Before production**
- M1–M4, M7–M12.
- Contract test suite and mock MIM API.
- Retrieval schedule window and the concurrency agreement with the VNA team.
- Decide on the dedicated receiver (Q1).
- Escalate the Q7 list to MIM Support.

**Later**
- L1–L9, the `PARTIAL` request status, a side-effect detector, StudyDescription narrowing at the VNA, and an operator dashboard over `vJobProgress`.

## 5. Patches

The fixes for H1–H4 are in commit `a94acf3` (`git show a94acf3`). Later work is tracked in
`2026-12-03-repo-review.md`. Summary:

| Finding | Files |
|---|---|
| H1 | `Orchestrator.cs`: `ReconcileUnknownAsync` and the rewritten `FindMatchingMimJobAsync` (strict fit, uniqueness, hold-off when attribution is uncertain) |
| H2 | `Mim.cs`: `TransferOutcome.NotSent`, token and 401/403 handling. `Repository.cs`: `RevertSubmitAsync`. `Orchestrator.cs`: circuit breaker in `SubmitPendingAsync` |
| H3 | New `SingleInstanceGuard.cs`. `Program.cs` registration. `Orchestrator.cs` and `IntakeWorker.cs` check it every cycle |
| H4 | `JobFile.cs`: MOVE refused from clinical lists. `Options.cs` and `appsettings.json`: `ClinicalStagingLists`. README settings row updated |

Other changes in this pass: retargeted to `net10.0-windows` (Microsoft.Extensions.* and ProtectedData at 10.0.15), and added `MimVnaRetrieval.sln`, `global.json` (SDK 10.0.100, rollForward latestFeature) and `.gitignore` (excludes build output, job and result files, and secrets).
