# The process in detail

This page describes exactly what the engine does with a job file, in order, including the arithmetic of window
merging, the reconciliation rules, and every retry and limit. It is written from the code. The plain-language version
for submitters is [how it works](how-it-works.md); the settings named here are in the
[operator guide](operator-guide.md#settings); tables and columns are in the [architecture](architecture.md).

## The two workers

Two hosted workers do all the work. Both run only while this instance holds the
[single-instance lock](architecture.md#single-instance-lock), which they check at the start of every cycle.

| Worker | Cycle | Does |
|---|---|---|
| `IntakeWorker` | every `Service:FilePollSeconds` | Moves stable files from Inbox to Processing, then ingests each file in Processing that no job refers to yet. |
| `Orchestrator` | every `Service:EnginePollSeconds`, after a 5 second start-up delay | Runs one tick of eight passes (below). |

One tick of the engine runs these passes, in this order:

1. apply cancellations;
2. poll `SUBMITTED` transfers;
3. reconcile `UNKNOWN` transfers;
4. submit pending retrievals;
5. select series for requests whose retrievals have finished and queue copies;
6. submit pending copies;
7. close requests whose copies have finished;
8. close jobs, then write result files.

An exception in one item is logged and the engine moves on to the next item. An exception in a whole tick is logged
and the next tick runs on schedule.

## Lifecycles

### Job

```mermaid
stateDiagram-v2
    [*] --> VALIDATED: file accepted
    VALIDATED --> RUNNING: first transfer claimed
    VALIDATED --> COMPLETED: closed with no transfer claimed
    RUNNING --> COMPLETED: all requests done, no failures
    RUNNING --> COMPLETED_WITH_ISSUES: any request FAILED or REVIEW_REQUIRED, or a copy finished with an unlisted-series warning
    VALIDATED --> CANCELLED: cancel applied
    RUNNING --> CANCELLED: cancel applied
    COMPLETED --> [*]
    COMPLETED_WITH_ISSUES --> [*]
    CANCELLED --> [*]
```

A job that never submits anything (for example a job whose request list ends with no retrievals) can close straight
from `VALIDATED` to `COMPLETED`. The terminal statuses are the same ones the submitters see in the
[results guide](results.md#job-statuses).

### Request

```mermaid
stateDiagram-v2
    [*] --> PENDING: job accepted
    PENDING --> COPYING: series selected
    PENDING --> NO_MATCH: nothing eligible
    PENDING --> REVIEW_REQUIRED: identity or study unclear, or several studies
    PENDING --> FAILED: a retrieval failed
    PENDING --> CANCELLED: retrieval cancelled or job cancelled
    COPYING --> COMPLETED: every copy FINISHED
    COPYING --> FAILED: a copy failed
    COPYING --> CANCELLED: job cancelled
    COMPLETED --> [*]
    NO_MATCH --> [*]
    REVIEW_REQUIRED --> [*]
    FAILED --> [*]
    CANCELLED --> [*]
```

Request statuses are described for submitters in the [results guide](results.md#request-statuses). A request is
**open** until it reaches `COMPLETED`, `NO_MATCH`, `REVIEW_REQUIRED`, `FAILED` or `CANCELLED`.

### Transfer

A **transfer** is one call to `POST /transfer`: a `RETRIEVE` (VNA to the MIM receiver, one per patient, modality and
merged window) or a `COPY` (staging list to destination, one per group of selected series).

```mermaid
stateDiagram-v2
    [*] --> PENDING: created
    PENDING --> UNKNOWN: claimed just before the POST
    PENDING --> CANCELLED: job cancelled
    UNKNOWN --> SUBMITTED: MIM accepted, or a MIM job was adopted
    UNKNOWN --> PENDING: not sent, no series yet, or no MIM job found
    UNKNOWN --> NO_SERIES: retrieval found nothing
    UNKNOWN --> FAILED: rejected, out of attempts, unattributed past stall limit, or job ID conflict
    SUBMITTED --> FINISHED: every MIM job FINISHED
    SUBMITTED --> FAILED: a MIM job failed, or stalled, or short copy
    FINISHED --> [*]
    NO_SERIES --> [*]
    FAILED --> [*]
    CANCELLED --> [*]
```

| Status | Terminal | Meaning |
|---|:-:|---|
| `PENDING` | No | Waiting to be submitted. Also the state after a retry is queued; `NextAttemptAt` says when it is due. |
| `UNKNOWN` | No | The row was claimed (attempt counted, `SubmittedAt` set) and the POST was made or is in flight, but its outcome is not settled: the answer was lost, ambiguous, or has not come back yet. Reconciliation settles it. |
| `SUBMITTED` | No | MIM accepted the request and returned one or more job IDs. The engine polls those jobs. |
| `FINISHED` | Yes | Every MIM job finished. For a retrieval the series MIM listed are stored. For a copy MIM listed at least as many series as were requested. |
| `NO_SERIES` | Yes | A retrieval for which MIM answered "no series" (nothing in the window). Not an error. A request whose retrievals all ended this way becomes `NO_MATCH`. |
| `FAILED` | Yes | MIM rejected it, a MIM job failed, it stalled, a copy came back short, the attempts ran out, or a job ID clashed. `FailureReason` says which. Never retried. |
| `CANCELLED` | Yes | Cancelled before it was submitted. |

The active statuses (the ones that count against the concurrency limits) are `UNKNOWN` and `SUBMITTED`. The terminal
set the engine uses is `FINISHED`, `NO_SERIES`, `FAILED` and `CANCELLED`.

## Intake

Intake has two steps each cycle. Every step is idempotent, so a crash at any point is safe.

### Step 1: Inbox to Processing

The worker lists `*<Service:JobFileExtension>` files in the Inbox. For each file it remembers the size and last-write
time. When a later scan finds both unchanged, and the file has been seen for at least `Service:FileStableSeconds`,
it moves the file to Processing as `yyyyMMdd-HHmmss_<original name>`. Any change restarts the wait. A locked file is
retried at the next scan. In practice a file is taken between one and two poll intervals after the copy finishes
(about 15 to 30 seconds by default).

### Step 2: ingest

Each file in Processing that no job row refers to (looked up by path) is ingested, in name order. A file that was
accepted stays in Processing until its results are written.

1. **Size.** More than 10 MB is rejected before it is read.
2. **Hash and decode.** The SHA-256 of the bytes is taken. The bytes must be valid UTF-8 (a UTF-8 byte order mark is
   allowed). UTF-16 and invalid UTF-8 are rejected with a "save as UTF-8" message.
3. **Duplicate.** A job with the same SHA-256 already exists: rejected with the existing job ID. There is a unique
   index on the hash.
4. **Parse and validate.** The format line, every directive (against the allow-lists and limits), the CSV header and
   every row are checked, and all problems found at that stage are reported together. With `--on-row-error=skip`, a
   bad row becomes a warning and is left out. Any error rejects the file.
5. **Resolve locations.** The source, staging AE, staging list and destination are looked up in MIM (a fresh
   `GET /search-sources` and `GET /send-to-destinations`). A name that matches nothing or several locations rejects
   the file. If MIM, the token or the network is unavailable, the file simply stays in Processing and is retried at the
   next cycle.
6. **Plan.** The retrievals are planned (next section) and a `POST /transfer` body is built for each.
7. **Store.** In one SQL transaction: the job (`VALIDATED`), one request per row (`PENDING`, with its window), one
   `RETRIEVE` transfer per planned retrieval (`PENDING`, with the exact body to send), the links between them, and
   the audit events `JOB_ACCEPTED` and one `JOB_WARNING` per warning. A failure part-way stores nothing, so the file
   stays in Processing and is retried at the next cycle.

| Outcome | What happens |
|---|---|
| Accepted | A job row exists; the file stays in Processing until the results are written. |
| Rejected (a validation or location error, size, decode, duplicate) | The original is moved to `Archive` as `rejected_<name>` and the report is written to `Rejected` as `<name>.errors.txt`, where `<name>` is the name in Processing, including its time prefix. If that name exists, a time stamp is added. Only the report is visible to submitters; the original contains MRNs. |
| Transient problem (SQL, disk, timeout, MIM unreachable, no permission) | The file stays in Processing and is retried at the next cycle. The warning is logged on the 1st, 2nd, 4th, 8th ... consecutive failure of the same file, so an outage does not flood the log. |
| Any other unexpected error | The file is rejected with a generic internal-error message (the exception text is kept out of the submitter-visible report; it is in the event log). |

## Planning

Planning turns the rows of a job into the smallest sensible set of VNA retrievals.

For each modality in the job (in the order written), and for each patient (rows are grouped by MRN, letter case
ignored):

1. Each row gives a window from `reference_date - W` to `reference_date + W` days inclusive, where `W` is
   `--window-days`. A window spans `2W + 1` calendar days, and its end minus its start is `2W` days.
2. The windows are sorted by start, then end.
3. Walking the sorted list with a current merged window `C`, the next window `N` is merged into `C` when both hold:
   - `N.start` is on or before `C.end + 1 day` (they overlap or touch); and
   - `max(N.end, C.end) - C.start` is at most `Service:MaxMergedWindowDays` days.

   Merging extends `C.end` and records the request ID. Otherwise `C` is closed and `N` starts a new retrieval.
4. A window that is longer than `Service:MaxMergedWindowDays` on its own (for example `W = 90` gives `2W = 180`
   days against the default 120) is never split and never rejected. It becomes its own retrieval, and nothing is
   merged into it that would make it longer.

Each retrieval asks MIM for the patient ID, the modality and an inclusive study-date range, and nothing else. The
patient ID is written as in the first row of the group. Every request is linked to one retrieval per modality.

Worked examples with `W = 15` and the default limit of 120 days:

| Reference dates (days apart) | Windows | Result |
|---|---|---|
| Two dates 14 days apart | Each window spans 30 days and they overlap | One retrieval spanning 44 days |
| Two dates 31 days apart | The second window starts the day after the first ends (they touch) | One retrieval spanning 61 days |
| Two dates 32 days apart | One day lies between the windows, which is more than the one-day gap allowed | Two retrievals |
| Dates every 30 days | Each new window adds 30 days to the span: 30, 60, 90, 120, then 150 | The first four dates merge (120 days, the limit); the fifth starts a new retrieval |

Every retrieval pulls the **whole** merged window into the staging list. Selection later decides, request by
request, what is copied onward.

## Retrieval: submit and poll

### Submit (pass 4 for retrievals, pass 6 for copies)

For each kind, free slots are the global limit (`Service:MaxConcurrentRetrievals` or `Service:MaxConcurrentCopies`)
minus the transfers of that kind that are `UNKNOWN` or `SUBMITTED`. Due `PENDING` transfers (a `NextAttemptAt` that is
empty or past, of jobs that are `VALIDATED` or `RUNNING` and not cancel-requested) are read in job then transfer
order, at most 200 per pass, and submitted while slots remain. A retrieval also respects its job's `--max-concurrent`.
Because the order is by job, a large early job is served before a later small one.

For each transfer:

1. The engine lock is checked again. If it was lost, the pass stops.
2. The transfer is **claimed** with a compare-and-swap in SQL: `PENDING` to `UNKNOWN`, `Attempts` plus one,
   `SubmittedAt` now, a new `ClaimToken`, and only if the job is not cancel-requested. If the claim fails (another
   instance or a cancel got there first), no POST is made.
3. The first claim of a `VALIDATED` job moves the job to `RUNNING`.
4. The body is POSTed to `transfer`. The POST is deliberately **not** cancelled by service shutdown (an interrupted POST
   would leave its outcome uncertain); the HTTP timeout still bounds it.
5. The result decides what happens:

| MIM answer | Engine result |
|---|---|
| Accepted with one or more job IDs | `SUBMITTED`; the first ID is `MimJobId`, the rest go to `AdditionalMimJobIds`. If an ID is already attached to another transfer (unique index), the transfer is `FAILED` and `MIM_JOB_ID_CONFLICT` is audited. |
| `NO_SERIES` for a retrieval | `NO_SERIES` (terminal, no retry). |
| `NO_SERIES` for a copy | Back to `PENDING`, due in `Service:CopyNoSeriesRetryMinutes`, while the attempt count is below `Service:MaxSubmitAttempts`; then `FAILED` ("Selected series were not found in the staging list."). |
| Rejected (any other MIM error) | `FAILED`, audit `TRANSFER_REJECTED`, never retried. |
| Not sent (token missing or unreadable, 401, 403, 429) | Back to `PENDING` without using an attempt, due when the pause ends. **All** submissions (both passes) pause for 5 minutes. |
| Uncertain (no response, client timeout, 408 or 5xx, `FORWARD_TIME_OUT`, an unexpected reply) | Stays `UNKNOWN`, audit `SUBMIT_UNCERTAIN`. It is never resent immediately; [reconciliation](#reconciliation) settles it. |

For a rejection and for a job ID conflict, the `FAILED` mark is committed before its audit event (`TRANSFER_REJECTED`
or `MIM_JOB_ID_CONFLICT`) and is never rolled back: MIM has answered, and a transfer left `UNKNOWN` could be submitted
again. The event is written only when the mark was applied. When it was not (another writer settled or claimed the
transfer in the meantime), nothing is written and the service log has a warning. If writing the event fails, the
transfer stays `FAILED` and the error is logged.

Every update after the POST applies only while the transfer still holds this submission's claim. When a `NO_SERIES`
mark, retry or `FAILED` mark, or the return to `PENDING` after a submission that was not sent, is refused for that
reason, the transfer stays as the other writer left it and the service log has a warning with the error code. After a
refused return to `PENDING`, submissions still pause.

The pause is held in memory, so restarting the service clears it; a still-broken token is then found again on the
next submission. The exact mapping of HTTP replies is in [the architecture](architecture.md#how-replies-are-classified).

### Poll (pass 2)

Every `SUBMITTED` transfer is polled with `GET job-history/<id>` for each of its job IDs, each tick. The decision for
one transfer:

| Situation | Result |
|---|---|
| A network or MIM error while polling | Left for the next tick (a warning is logged). |
| A job ID MIM no longer has (HTTP 404) | Wait. Once older than the stall limit: `FAILED`, "MIM job history not found." |
| Every job is `FINISHED`, retrieval | The series MIM listed are stored (`mvr.RetrievedSeries`), and the transfer is `FINISHED` with the series count, in one transaction. |
| Every job is `FINISHED`, copy, every requested series listed | `FINISHED`. Series are compared by UID (`mvr.RequestSeries`); a UID listed twice, or one that was not requested, does not count. |
| Every job is `FINISHED`, copy, some requested series not listed | `FINISHED` with the warning "MIM job history lists n of m series; verify the unlisted series at the destination (unlisted: j MR)", audit `COPY_SERIES_UNLISTED`. Each request whose own series were unlisted gets the same kind of warning, with its own counts, in its message; a request sharing the copy whose series were all listed gets none. Once the next warning would push a request's message past 1000 characters, all its warnings are replaced by one sentence, "k copies list fewer series than requested (unlisted: j MR, ...); see COPY_SERIES_UNLISTED in the audit trail.", where k is the number of copies that warned about this request's own series ("1 copy lists ..." when k is 1) and each j is a count of unlisted series; later warnings update that sentence. The sentence goes after the request's other text; if both together would pass the limit, the other text is cut (ending in "…") and the sentence is kept whole. If the sentence alone would pass the limit, its least frequent modalities are merged into one "j other modalities" entry, which later merges add to; from then on the per-modality totals are approximate, while k and the sum of the counts stay exact. The transfer status, the audit event and the request warnings are written in one transaction, so a stop or error part-way writes none of them and the next poll settles the copy again. The job closes `COMPLETED_WITH_ISSUES` (see [Close-out](#close-out)). Stored series short of the expected count count as unlisted ("unknown modality"). MIM lists only the series that triggered the job, so a short list does not prove a series is missing, and the API cannot query the destination. |
| Every job is `FINISHED`, copy, none of the requested series listed | `FAILED`: "MIM finished but its job history lists none of the m series requested.", audit `TRANSFER_FAILED`. |
| Every job is `FINISHED`, copy with no stored series (`mvr.RequestSeries`) | Compared by count with `ExpectedSeriesCount`: `FAILED` with "MIM finished but matched only n of m series in the staging list." when fewer are listed, otherwise `FINISHED`. |
| At least one job failed in MIM (`FAILED`, `CANT_RETRY`, `REJECTED` or `CANCELLED`) and none is still active | `FAILED` with MIM's reasons, audit `TRANSFER_FAILED`. |
| Still active and older than the stall limit | `FAILED` with the reason `Still <status> after n min. The MIM job may still be running; verify in MIM before resubmitting.` The audit event is `TRANSFER_STALLED`. The MIM job is not cancelled. |
| Otherwise | Only the checked time and MIM status are updated. |

Where a row above names `TRANSFER_FAILED` or `TRANSFER_STALLED`, the `FAILED` status and the audit event are written
in one transaction. A stop or error part-way writes neither, the transfer stays `SUBMITTED`, and the next tick decides
again. If the audit event cannot be written at all, the transfer therefore stays `SUBMITTED`, even past the stall
limit, until the cause is fixed.

Each `FINISHED` or `FAILED` mark above applies only while the transfer still holds the claim the pass read with it.
When a mark is refused for that reason (another writer settled or claimed the transfer in the meantime), the transfer
row and its audit trail are left as the other writer left them. The service log has a warning that names the mark and
its cause; for a copy that would have finished with a warning, no request gets that warning either. The series of a
finished retrieval are stored in the same transaction as its mark, so a refused mark stores none of them, and a stop or
error part-way writes neither and leaves the transfer `SUBMITTED` for the next tick.

The stall limit is `Service:RetrievalStallMinutes` for a retrieval and `Service:CopyStallMinutes` for a copy,
measured from `SubmittedAt`. In testing a 33-series brain MR window took about 8.5 minutes.

The MIM job statuses the engine understands:

| MIM status | Engine treats it as |
|---|---|
| `WAITING`, `RUNNING`, `STUDY_ARCHIVE_WAIT`, `RETRY_ON_FAIL` | In progress. |
| `FINISHED` | Done. |
| `FAILED`, `CANT_RETRY`, `REJECTED`, `CANCELLED` | Failed in MIM. |

## Selection

A request is ready for selection when its job is `VALIDATED` or `RUNNING` and not cancel-requested, the request is
`PENDING`, and every retrieval linked to it is terminal (`FINISHED`, `NO_SERIES`, `FAILED` or `CANCELLED`).

1. If any linked retrieval is `FAILED`, the request becomes `FAILED` with "VNA retrieval failed:" and the reasons.
   Otherwise, if any is `CANCELLED`, the request becomes `CANCELLED`.
2. Otherwise the series from all its retrievals are given to `SelectionEngine.Select`. This is pure logic with no I/O.
   Duplicate series UIDs count once. Per series, in order:
   1. no Study Date: recorded as not selected (not copied), reason `NO_STUDY_DATE`; never a review;
   2. study date outside the request's own window (whole days, inclusive): ignored, no decision (it belongs to
      another request of a merged retrieval);
   3. no Patient ID: `MISSING_PATIENT_ID`; a Patient ID (trimmed, letter case ignored) that differs from the MRN:
      `PATIENT_ID_MISMATCH`;
   4. the series description contains an `--exclude-series` term (case ignored): `EXCLUDED_SERIES_DESCRIPTION`;
   5. `study_description_contains` is set and the study description lacks it: `STUDY_DESCRIPTION_FILTER`;
   6. otherwise the series is eligible.
3. If any series had a missing or mismatching Patient ID, the request goes to `REVIEW_REQUIRED` and every eligible
   series is `HELD_PATIENT_ID_MISMATCH`. Nothing is copied.
4. If any eligible series lacks a Study Instance UID, the request goes to `REVIEW_REQUIRED` and every eligible series
   is `REVIEW_NO_STUDY_UID`. Nothing is copied.
5. Eligible series are grouped into studies by Study Instance UID. A study's date is its earliest series date. Studies
   are ordered by the distance in whole days between that date and the reference date, then on or before the
   reference date first, then the earlier study time text, then the UID.
6. No studies: `NO_MATCH` ("No eligible series in the window after filters.").
7. `REVIEW_IF_MULTIPLE` with more than one study: `REVIEW_REQUIRED`, every series `REVIEW_MULTIPLE_STUDIES`.
8. Otherwise `ALL_MATCHES` selects every study and the other rules select the first. Chosen series are `SELECTED`,
   the rest `NOT_CLOSEST_STUDY`. The request becomes `COPYING`.

The reason codes are described for submitters in [selection reasons](results.md#selection-reasons). The selection
rule is applied per request, so `CLOSEST_STUDY` picks one study per request across all its modalities.

The outcome is saved in one transaction: the request status, message, matched study count, selected series count, a
row in `mvr.RequestSeries` for each decision and, for `COPYING`, the new copy transfers.

Each of these request updates (the `FAILED` or `CANCELLED` mark in step 1, or the saved outcome) applies only while the
request is still `PENDING`. If another writer changed it after the pass read it (for example, a cancellation), nothing
is written: no decisions are stored and no copy is queued, and the service log has a warning that names what was not
recorded.

## Copy

For `COPYING`, the selected series are copied from the staging list to the destination:

- A series already queued by another request of the same job (in a copy transfer that is not `FAILED` or `CANCELLED`)
  is not queued again: the request shares that copy transfer. A series selected by two requests is therefore copied once.
- The remaining series are split into groups of `Service:MaxSeriesPerCopyRequest`. Each group is one `COPY`
  transfer with the expected series count. A group of one filters on one exact SeriesInstanceUID; a larger group uses
  an OR of UIDs (see [verification](known-limitations.md#verify-or-group)).
- The body names the staging list as the source and the destination list by its server and patient list name, with
  the operation `COPY` or `MOVE` from the job. The submit and poll rules are the same as for retrievals, with
  `Service:MaxConcurrentCopies` and `Service:CopyStallMinutes`.

## Close-out

**Requests (pass 7).** A `COPYING` request whose copy transfers are all terminal becomes `COMPLETED` if every one is
`FINISHED`, otherwise `FAILED` with "n of m copy transfers failed:" and the distinct reasons, separated by `|` ("no
reason recorded" for a copy without one). Either way the existing message, including any unlisted-series warnings, is
kept (after the failure text). If the warnings would push the message past
1000 characters they become the one summary sentence (see the unlisted-series row of the polling table); on a `FAILED`
request the failure text comes first, then any other text, then the warnings or the summary, and if that is still too
long the failure text and the other text are cut (ending in "…") and the summary is kept whole. The summary leaves at
least the first 200 characters of the failure text and other text: if it would not, more of its modalities are merged
into "j other modalities".

The update applies only while the request is still `COPYING`. If another writer changed it after the pass read it,
nothing is written and the service log has a warning that names the mark that was not recorded.

**Jobs (pass 8).** A `VALIDATED` or `RUNNING` job closes when it has no open request and no `UNKNOWN` or `SUBMITTED`
transfer. It becomes `COMPLETED_WITH_ISSUES` if any request is `FAILED` or `REVIEW_REQUIRED`, or if at least one copy
transfer of the job finished with an unlisted-series warning, else `COMPLETED`; the time is recorded and `JOB_COMPLETED`
or `JOB_COMPLETED_WITH_ISSUES` is audited with the request counts. When copies warned, the detail also ends with
`UNLISTED_COPIES=n`, the number of such copy transfers (a copy shared by several requests counts once). A request
whose only issue is such a warning stays `COMPLETED`. A `NO_MATCH` alone does not make a job "with issues".

The final status and its audit event are written in one transaction. A stop or error part-way writes neither, the job
stays active, and the next tick closes it. A failure on one job is logged and does not stop the others closing.

A job with a cancel request is never closed by this pass, even when all its requests are terminal: it waits for
[pass 1](#cancellation) of the next tick, which makes it `CANCELLED`. The rule is applied again in the database when
the close is written: the update only changes a job that is still `VALIDATED` or `RUNNING` and has no cancel request.
So a `cancel` that arrives while the pass is running still wins, and a job that something else has already ended keeps
its status. In both cases nothing is written, no event is audited, and the service log has a warning.

## Results

Once a job is `COMPLETED`, `COMPLETED_WITH_ISSUES` or `CANCELLED` and its results are not yet written, the result
writer runs (every tick until it succeeds):

1. `{jobId:D6}_{jobName}.requests.csv` and `.series.csv` are written to `Service:CompletedPath` as UTF-8 without a
   byte order mark. Each is written to a `.tmp` file and renamed, so a half-written file is never visible.
2. The original job file (which contains MRNs) is moved from Processing to `Service:ArchivePath` as
   `{jobId:D6}_<name>`; a name collision gets a GUID suffix, and nothing is overwritten.
3. The job is marked results-written and its stored path is updated to the archived file.

The columns and their meaning are in the [results guide](results.md). The files contain no MRN. A text value that
starts with `=`, `+`, `-`, `@`, a tab or a carriage return gets a leading apostrophe so spreadsheets do not treat it
as a formula. A failure (disk, permission, SQL) is logged and retried on the next tick; one job's failure does not
stop the others.

## Reconciliation

A transfer is marked `UNKNOWN` **before** its POST. If the reply is lost or ambiguous it stays `UNKNOWN`, and pass 3
decides whether MIM ever created a job. The engine never resends immediately.

**Searching MIM.** If any transfer is `UNKNOWN`, the engine queries `GET recent-activity/<status>?updated-since=<t>`
once for each of the nine MIM statuses (`WAITING`, `RUNNING`, `STUDY_ARCHIVE_WAIT`, `RETRY_ON_FAIL`, `FINISHED`,
`FAILED`, `CANT_RETRY`, `REJECTED`, `CANCELLED`), with `t` two minutes before the oldest submission time. It keeps only
jobs whose rule name starts with `MIM Assistant API Rule Transfer`. If MIM cannot be queried, the whole pass is
deferred to the next tick.

**Candidates for a transfer.** A MIM job is a candidate only if its received time can be read and is no earlier than
five minutes before the transfer's `SubmittedAt` (the allowance covers clock differences), and its job ID is not
already recorded on any transfer (as `MimJobId` or in `AdditionalMimJobIds`).

**Does a job fit a transfer?** For each candidate:

| Transfer kind | The job fits when |
|---|---|
| `RETRIEVE` | its Patient ID equals the transfer's MRN (trimmed, case ignored), **and** its source AE title equals the source AE of the job's resolved source location, **and** it lists at least one series and **every** listed series has the transfer's modality and a study date inside the transfer's window. |
| `COPY` | the transfer expects at least one series UID, the job lists at least one series, and **every** listed UID is among those the transfer expects. |

A candidate that lists no series (for a retrieval, one already matching the patient and the source AE) cannot be judged. If it is still active (not `FINISHED`, `FAILED`, `CANT_RETRY`,
`REJECTED` or `CANCELLED`) it counts as a **possible** match. A finished or failed job with no series moved nothing,
so it is ignored and never blocks a resubmission.

**Uniqueness.** If any other `UNKNOWN` transfer of the same kind would also accept any fitting job (for example
adjacent windows of one patient), none of the jobs is adopted, and they all count as possible.

**Decision for each `UNKNOWN` transfer**, in order:

| Condition | Action |
|---|---|
| One or more fitting jobs, none contested | **Adopt** all of them: the transfer becomes `SUBMITTED` (first ID as `MimJobId`, the rest as additional IDs), and `RECONCILED` is audited. Adopted jobs are removed from the candidate set of the other transfers in this pass. An ID that clashes with another transfer fails the transfer (`MIM_JOB_ID_CONFLICT`). |
| Nothing adopted and the transfer is younger than `Service:ReconcileGraceMinutes` | Do nothing yet. |
| Nothing adopted, older than the grace period, and at least one possible match exists | **Hold.** Never resubmit, because that could duplicate a transfer. Once older than the stall limit, mark it `FAILED` ("n unattributed MIM job(s) could belong to this transfer; not resubmitted. Verify in MIM.") and audit `TRANSFER_FAILED`. |
| Nothing adopted, older than the grace period, no possible match, attempts below `Service:MaxSubmitAttempts` | **Resubmit:** back to `PENDING`, due now, and `RESUBMIT` is audited. |
| The same, with the attempts used up | `FAILED`: "Submission outcome unknown after n attempts; no matching MIM job found. Check the MIM Assistant service log." Audit `TRANSFER_FAILED`. |

For an adoption and for the last three rows, the status change (`SUBMITTED`, `FAILED`, or back to `PENDING`) and its
audit event (`RECONCILED`, `TRANSFER_FAILED` or `RESUBMIT`) are written in one transaction. A stop or error part-way
writes neither, the transfer stays `UNKNOWN`, and the next tick decides again. An adoption is audited only when the
transfer was still `UNKNOWN` under the same claim. The exception is a job ID conflict: its `FAILED` mark is committed
before `MIM_JOB_ID_CONFLICT` is audited, as for a submission.

Each of these status changes applies only while the transfer still holds the claim the pass read with it. When one is
refused for that reason (another writer settled or claimed the transfer in the meantime), nothing is written, the
transfer stays as the other writer left it, and the service log has a warning that names what was not recorded: the
adopted MIM job, the `FAILED` mark of a held transfer or of one out of attempts, or the resubmission.

Age is measured from `SubmittedAt`. The verification plan for this behaviour is in
[verification of reconciliation](known-limitations.md#verify-reconciliation).

## Retries, limits and stalls

There is no exponential back-off anywhere: every wait is a fixed setting.

| Situation | Behaviour | Limit |
|---|---|---|
| MIM refused the token or throttled (not sent) | Transfer goes back to `PENDING` without using an attempt; every submission pauses 5 minutes (a constant, held in memory). | No limit. |
| Uncertain submission | `UNKNOWN`, then [reconciliation](#reconciliation). | Grace `Service:ReconcileGraceMinutes`; at most `Service:MaxSubmitAttempts` submissions in all. |
| Retrieval answered `NO_SERIES` | Terminal `NO_SERIES`. | No retry. |
| Copy answered `NO_SERIES` | Retried every `Service:CopyNoSeriesRetryMinutes`. | Until `Service:MaxSubmitAttempts` submissions, then `FAILED`. |
| MIM rejected the request (other errors) | `FAILED`, audited as `TRANSFER_REJECTED`. | Never retried. |
| Transient error while polling or reconciling | Left for the next tick. | No limit. |
| MIM job not finished | Polled every `Service:EnginePollSeconds`. | `Service:RetrievalStallMinutes` or `Service:CopyStallMinutes`, then `FAILED` ("verify in MIM"). |
| Copy finished with some requested series not listed by MIM | `FINISHED` with a warning (`COPY_SERIES_UNLISTED`); the job closes `COMPLETED_WITH_ISSUES`. A request's warnings become one summary sentence once they would pass 1000 characters. | No retry. Verify the unlisted series at the destination. |
| Copy finished with none of the requested series listed by MIM | `FAILED`. | No retry. |
| Intake problem that may pass (SQL, disk, MIM unreachable) | The file stays in Processing and is retried every `Service:FilePollSeconds`. | No limit. |
| Result writing failed | Retried every tick. | No limit. |

`Service:MaxSubmitAttempts` counts submissions of one transfer. The claim counts an attempt as it is made, and a
not-sent outcome gives the attempt back.

## Cancellation

`cancel <jobId>` sets `CancelRequested` and audits `CANCEL_REQUESTED`. Pass 1 of the next tick, for each active job with
the flag:

- all `PENDING` transfers of the job become `CANCELLED` ("Cancelled before submission.");
- all `PENDING` and `COPYING` requests become `CANCELLED` ("Job cancelled.", followed by the request's existing
  message, including any unlisted-series warnings, composed as for a failed request in pass 7);
- the job becomes `CANCELLED` immediately and `JOB_CANCELLED` is audited.

These changes and the audit event are written in one transaction. If it fails, nothing changes: the job stays active
with its cancel request, none of its pending work is submitted or selected meanwhile, pass 8 does not close it, and the
next tick tries again. A failure on one job is logged and does not stop the others being cancelled.

The cancellation only applies to a job that is still `VALIDATED` or `RUNNING` when it is written. If something else
has ended the job since the pass read it, nothing changes: the job keeps its status, its transfers and requests are
not touched, no `JOB_CANCELLED` is audited, and the service log has a warning.

After that, no pending transfer of the job is submitted, and the job is no longer in the set the engine closes.
Transfers that are `UNKNOWN` or `SUBMITTED` are **not** touched, because the MIM API has no cancel endpoint: they are
still polled, and their images still arrive. The result files are written in pass 8 of the same tick and do not reflect
later changes. See [cancel semantics](operator-guide.md#cancel-semantics).

## Single-instance lock

At most one instance may drive a database. The workers skip a cycle unless this instance holds the lock, the
submit passes check it again before each POST, and the claim of a transfer is a compare-and-swap in SQL. Details are
in the [architecture](architecture.md#single-instance-lock).
