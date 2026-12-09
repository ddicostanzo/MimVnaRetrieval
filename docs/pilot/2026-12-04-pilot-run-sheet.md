# Pilot run sheet: open checks before production use (2026-12-04)

Covers two of the items in [known limitations](../guide/known-limitations.md#not-yet-verified-test-before-production-use):
[several series per copy request](../guide/known-limitations.md#verify-or-group) (Test A, passed 2026-12-07) and
[reconciliation matching](../guide/known-limitations.md#verify-reconciliation) (Test B, B1 and B2 passed 2026-12-07). Test C checks a
job file saved by Excel (passed 2026-12-07). The
[event rules](../guide/known-limitations.md#verify-event-rules) and [retention](../guide/known-limitations.md#verify-retention) items are resolved.
[Several MIM job IDs per POST](../guide/known-limitations.md#verify-multi-job-ids) can't be forced; watch for it during the pilot.

**Do not record MRNs, names, or UIDs in this file or in tickets.** Refer to job IDs, transfer IDs, and MIM job IDs.

## Setup (all tests)

- Use **one test patient** whose study has at least 6 series that survive selection.
- Destination: `Temp Patient List` (non-production). `--final-op=COPY`.
- Note the MIM Assistant service log location; you need it in Test B.
- SQL access to `mvr` for the queries below. `MimVnaRetrieval.exe status <jobId>` shows the summary.

Handy queries (replace `@job`):

```sql
-- Transfers for a job
SELECT TransferId, Kind, Status, Attempts, ExpectedSeriesCount, SeriesCount,
       MimJobId, AdditionalMimJobIds, MimStatus, SubmittedAt, FailureReason
FROM mvr.Transfer WHERE JobId = @job ORDER BY TransferId;

-- Audit trail
SELECT EventTime, TransferId, EventType, Detail
FROM mvr.AuditEvent WHERE JobId = @job ORDER BY EventTime;

-- Series per copy request
SELECT CopyTransferId, COUNT(*) AS Series
FROM mvr.RequestSeries rs JOIN mvr.Request r ON r.RequestPk = rs.RequestPk
WHERE r.JobId = @job AND rs.CopyTransferId IS NOT NULL
GROUP BY CopyTransferId;
```

---

## Test A: several series in one copy request

1. Stop the service. In `appsettings.json` set `"MaxSeriesPerCopyRequest": 5`. Start the service.
2. Drop a one-row job file for the test patient (copy `examples/brain-mri-pilot.mimjob`, set
   `--destination=Temp Patient List` and a test `--job-name`).
3. Wait for the job to reach `COMPLETED` or `COMPLETED_WITH_ISSUES`.

**Pass:**
- "Series per copy request" shows a COPY transfer with 5 series (plus one with the remainder).
- That COPY transfer is `FINISHED` with `ExpectedSeriesCount = 5` and `SeriesCount = 5`.
- In the MIM client, all selected series are in `Temp Patient List`, none missing, none duplicated.

**Fail:** a COPY transfer `FAILED` with "matched only n of 5 series", or fewer series in MIM than selected.
Then set `MaxSeriesPerCopyRequest` back to 1 and keep it there.

Result: **PASS.** Job 1, one row, destination `Temp Patient List`. The retrieval (transfer 1) finished on its first
attempt with 15 series. The 15 selected series went in three COPY transfers (2, 3 and 4) of 5 each; all three
`FINISHED` on the first attempt with `ExpectedSeriesCount = 5` and `SeriesCount = 5`. 15 divides evenly by 5, so there
was no remainder transfer. The MIM client showed all 15 series in `Temp Patient List` once each, none missing and none
duplicated. Decision: the shipped default of `MaxSeriesPerCopyRequest` is now 5. Date/initials: 2026-12-07 DD

---

## Test B: reconciliation after an uncertain submission

Background: the service marks a transfer `UNKNOWN` just before each POST. If the reply is lost, the next pass
searches MIM's recent activity. A matching MIM job is adopted (`RECONCILED`); none after `ReconcileGraceMinutes`
(10) means resubmit (`RESUBMIT`); an unattributable candidate means wait, then `FAILED` at the stall limit.
A graceful service stop waits for an in-flight POST, so these tests simulate a lost reply directly.

Run with `MaxSeriesPerCopyRequest` at 5 (Test A passed).

### B1. Lost reply, job exists in MIM: must adopt, not resubmit

1. Drop a new one-row test job. Wait until its RETRIEVE transfer is `SUBMITTED` with a `MimJobId`. Write the MIM
   job ID down.
2. Stop the service. Simulate the lost reply:
   ```sql
   UPDATE mvr.Transfer
   SET Status = 'UNKNOWN', MimJobId = NULL, AdditionalMimJobIds = NULL, MimStatus = NULL
   WHERE TransferId = @transfer AND Status = 'SUBMITTED';
   ```
3. Start the service. Watch the audit trail for up to ~15 minutes.

**Pass:** a `RECONCILED` event adopting **the same** MIM job ID; no `RESUBMIT`; `Attempts` unchanged; MIM shows
only one retrieval job for this transfer; the job then completes normally.
If MIM hadn't listed the series yet, the adoption may come a pass or two later. That's expected.

### B2. Lost reply, nothing reached MIM: must resubmit once

1. Drop a new one-row test job and stop the service **before** it submits (right after it appears as `VALIDATED`
   in `status`; lengthen `EnginePollSeconds` temporarily if needed). Check the RETRIEVE transfer is `PENDING`.
2. Simulate a POST that never arrived:
   ```sql
   UPDATE mvr.Transfer
   SET Status = 'UNKNOWN', Attempts = Attempts + 1, SubmittedAt = SYSDATETIMEOFFSET()
   WHERE TransferId = @transfer AND Status = 'PENDING';
   ```
3. Start the service and wait ~12 minutes.

**Pass:** nothing happens for 10 minutes (grace), then one `RESUBMIT` event, a new submission
(`Attempts = 2`), and the job completes normally. MIM shows exactly one retrieval job for this transfer.

### B3. Real crash during a POST (optional, closest to production)

1. Drop a new one-row test job. Poll until the RETRIEVE transfer is `UNKNOWN` (POST in flight):
   ```powershell
   do { Start-Sleep 1; $s = Invoke-Sqlcmd -ServerInstance <server> -Database MimVnaRetrieval `
        -Query "SELECT Status FROM mvr.Transfer WHERE TransferId = <id>" } until ($s.Status -eq 'UNKNOWN')
   Stop-Process -Name MimVnaRetrieval -Force
   ```
2. Start the service and watch for ~15 minutes.

**Pass:** either `RECONCILED` (MIM got the POST) or, after 10 minutes, `RESUBMIT` (it didn't). Never both a
completed MIM job **and** a resubmission for the same transfer. Confirm in MIM there is exactly one retrieval job,
cross-checking the MIM Assistant service log around `SubmittedAt`.

Results: B1 **PASS.** Job 2: its RETRIEVE transfer was caught `SUBMITTED`, the service stopped and the reply cleared.
After the restart a `RECONCILED` event adopted the same MIM job ID about a minute later, with no `RESUBMIT` and
`Attempts` still 1. The job completed and the MIM client showed the 15 series.
B2 **PASS.** Job 3, with `EnginePollSeconds` raised to 600 to catch it before submission, then set back to 30. The
RETRIEVE transfer was set `UNKNOWN` with `Attempts` 1 and nothing sent. No event appeared during the grace; one
`RESUBMIT` came about 10 to 11 minutes after the job was accepted, the transfer was submitted with `Attempts` 2, the job
completed with the 15 series, and MIM showed one retrieval job.
B3 **not run** (optional; B1 and B2 cover both of its outcomes). Date/initials: 2026-12-07 DD

---

## Test C: a job file saved by Excel

The service accepts the commas Excel adds when it saves a CSV. This was tested only with files written to look like
Excel's output, so check one real file before submitters use Excel.

1. Open `docs/templates/job-template.csv` in Excel. Set columns A to E to **Text** first.
2. Fill in the directives for the test destination and at least **20** rows with `SYNTH` MRNs and the test patient's
   reference dates. Leave the `comment` column empty on most rows, and put a comma inside one quoted
   `study_description_contains` value.
3. Save as **CSV UTF-8**, rename to `.mimjob`, and run `MimVnaRetrieval.exe validate <file>`.

**Pass:** `validate` reports the file valid with the expected number of requests, and the description with the comma
is shown whole. If rows past about row 16 fail with `expected 5 fields, found 3` (Excel can stop padding there), record
it: the file is rejected safely, but the guide must then steer submitters away from saving whole files from Excel.
Also check that no MRN lost a leading zero.

Result: C **PASS.** Excel 16.0.20527 on a workstation, driven by automation (a real Excel save, not typed by hand):
the template opened, columns A to E set to Text, `SYNTH` rows filled in, saved as CSV UTF-8 (with a byte order mark)
and renamed to `.mimjob`. A 25-row file (most comments empty, `"BRAIN, AXIAL"` in one description) and a 40-row file
(columns D and E empty for over 30 rows in a row) were both reported valid by `validate`, with 25 and 40 requests and no
warnings. Excel padded every line to the full 5 fields, so it did not stop padding after about row 16 (CR-2 did not
occur). The parser read the description with the comma whole. The request IDs `0001` to `0040` kept their leading
zeros; the MRNs were `SYNTH` values, so the leading-zero check ran on the request ID column. Date/initials: 2026-12-07 DD

---

## After the tests

- Restore `EnginePollSeconds`. `MaxSeriesPerCopyRequest` was decided from Test A: it stays at 5, now the shipped default.
- Cancel or let finish any leftover test jobs; remove the test patient's data from `Temp Patient List`.
- Record the date and outcome of Test A and Test B in [known limitations](../guide/known-limitations.md#not-yet-verified-test-before-production-use).
- During the pilot, watch the audit trail for `MIM_JOB_ID_CONFLICT`, `TRANSFER_STALLED`, and any transfer with
  `AdditionalMimJobIds` set ([multi-job IDs](../guide/known-limitations.md#verify-multi-job-ids)).
