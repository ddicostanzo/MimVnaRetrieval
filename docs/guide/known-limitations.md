# Known limitations

This page records what is known about the service's edges: how the MIM Assistant API behaved in testing, the
items that are not yet verified (with their current status after the 2026-12-04 decisions), and a few behaviours of
the service that operators should know about. It is for operators, maintainers and reviewers.

Related pages: [operator guide](operator-guide.md), [the process](process.md), [security and PHI](security.md). The
checks still open are scripted in the [pilot run sheet](../pilot/2026-12-04-pilot-run-sheet.md). Decisions come from the
[repository review](../review/2026-12-03-repo-review.md) and the [code review](../review/2026-12-03-code-review.md).

## MIM API behaviour found in testing

These were found against a real MIM server in December 2026. The service is built around them.

| Behaviour | How the service handles it |
|---|---|
| A UTF-8 byte order mark (BOM) in the request body makes MIM reply `NO_PAYLOAD`. | Bodies are always written without a BOM. |
| `Request-Timeout` is in **seconds** (180000 was taken as 50 hours). | Sends `MimApi:RequestTimeoutSeconds` (180). |
| `FORWARD_TIME_OUT` can come back quickly and does not prove whether a job was created. | The transfer is `UNKNOWN`. The service searches `recent-activity` for a matching job before any resubmission, and never resends immediately. See [reconciliation](process.md#reconciliation). |
| A transfer from the VNA straight into a patient list is refused as "incompatible". | Step 1 always targets the MIM DICOM receiver (the staging AE). |
| A copy between two lists on the same MIM server shows **source equal to destination** in the job history, although the data lands correctly. | Results are verified in the MIM client. The job history's `destinationIdentifier` is not trusted. |
| A patient list identified only by `uniqueId` and `type` returned `NO_SERIES`. | Sources use the full identifier. The destination uses the server ID and patient list name, without the `uniqueId`, which copied correctly. |
| A query by SeriesInstanceUID alone against the VNA hung. | VNA queries always include Patient ID, modality and study date. |
| HTTP 429 (throttling) and 408 may come back without a MIM error code. | 429: nothing was sent, so submissions pause for 5 minutes and the transfer is retried without using an attempt. 408: the outcome is unknown, so it is reconciled before any resubmission. |
| `NO_SERIES` comes back immediately when nothing matches. | A retrieval ends `NO_SERIES` and the request may become `NO_MATCH`. For a copy the service retries later, in case Clinical is still indexing. |

## Not yet verified: test before production use

Four of these five items are resolved: two on 2026-12-04, and on 2026-12-07 several series per copy (pilot Test A) and
reconciliation matching (pilot Test B). The last, several MIM job IDs for one transfer, cannot be forced and is to be
watched for in the pilot. The pilot run sheet is [here](../pilot/2026-12-04-pilot-run-sheet.md): it holds the tests
and their results, and says what to watch for the multi-job case.

### Several series in one copy request {#verify-or-group}

**Status: resolved 2026-12-07 (pilot Test A). The default is now 5.**

A value of `Service:MaxSeriesPerCopyRequest` above 1 sends an OR group of SeriesInstanceUIDs in one copy request. Pilot
Test A ran a one-row job at 5 into a non-production patient list: 15 selected series went in three copy requests of 5,
each `FINISHED` with 5 of 5 series matched, and the MIM client showed all 15 series once each, none missing and none
duplicated. The default was raised from 1 to 5 on that result.

Values above 5 are not verified. In later runs at 5, a small share of copies finished in MIM with one requested series
missing from the job history, although every series had reached the destination. MIM's job history lists only the
series that triggered the job, and the API cannot query the destination, so the service cannot tell a series MIM left
off the list from one that was not copied. Such a copy now ends `FINISHED` with the warning "MIM job history lists n of
m series; verify the unlisted series at the destination" and an audit event `COPY_SERIES_UNLISTED`. The job then
closes `COMPLETED_WITH_ISSUES`, and its `JOB_COMPLETED_WITH_ISSUES` audit detail ends with `UNLISTED_COPIES=n`. Each
request keeps the warnings for its own series in its message; once the next warning would push the message past 1000
characters, the warnings are replaced by one sentence, "k copies list fewer series than requested (unlisted: n MR, ...);
see COPY_SERIES_UNLISTED in the audit trail." (k counts the copies that warned about that request's own series;
"1 copy lists" when k is 1), and later warnings update it. Check those series in the MIM client. Setting the value
back to 1 is not needed for this warning alone. A copy whose history lists none of the requested series still ends
`FAILED`.

### Event rules on the receiver AE {#verify-event-rules}

**Status: resolved on 2026-12-04.**

The automatic rules on the receiving AE (Prior Fetching, ProtegeAI and Fusion workflows) fire only on **simulation**
series whose description carries a number such as `1.1`. Diagnostic imaging does not trigger them, so retrievals can
use this AE. Keep the default receiver.

Residual risk: a diagnostic series description that happens to contain a matching number. If one turns up, add the
description to `--exclude-series` (which stops it reaching the destination, but not the staging list) or move to a
dedicated receiver AE. A dedicated receiver would need the VNA team to add it as a move destination.

### Retention in Clinical {#verify-retention}

**Status: resolved on 2026-12-04.**

Studies copied into the staging list (Clinical) are removed by MIM Clinical's regular purge. No separate clean-up is
needed. Because the whole retrieved window lands in Clinical, including series that are later excluded or not selected, the
decision of 2026-12-04 also says to limit the rights to operators (the SQL rights are in the
[operator guide](operator-guide.md#install-step-by-step)). `MOVE` from Clinical stays refused (`Service:ClinicalStagingLists`), because it could delete
series that existed before the retrieval.

### Reconciliation matching {#verify-reconciliation}

**Status: resolved 2026-12-07 (pilot Test B, parts B1 and B2). The crash case (B3) was not run.**

Pilot Test B simulated a lost reply on a non-production list. In B1 the MIM job existed: the service adopted the same
job (`RECONCILED`), did not resubmit, and `Attempts` stayed at 1. In B2 nothing had reached MIM: the service waited out
the 10-minute grace, resubmitted once (`RESUBMIT`, `Attempts` 2), and MIM showed one retrieval job. Both jobs then
completed. B3 (killing the process while a POST is in flight) was not run; B1 and B2 cover both of its possible
outcomes, but not the timing of a real crash.

After an uncertain submission the service searches MIM's recent activity (all nine statuses, from two minutes before the
oldest submission) for jobs whose rule name starts with `MIM Assistant API Rule Transfer`. A job is **adopted** only if:

- it is not already attached to another transfer;
- every series it lists fits this transfer (for step 1 the Patient ID, source AE, modality and a study date inside the
  window; for step 2 the SeriesInstanceUIDs are among those requested);
- no other `UNKNOWN` transfer of the same kind fits the same job.

If a job that could be this transfer's exists but cannot be attributed (it is still running with no series listed, or
several transfers fit it), the service does **not** resubmit, because that could duplicate the transfer. It waits, and
after the stall limit marks the transfer `FAILED` with "unattributed MIM job(s) could belong to this transfer". A
finished or failed MIM job with no series does not block a resubmission. If nothing fits, the service resubmits, up
to `Service:MaxSubmitAttempts` in all.

The exact rules are in [reconciliation](process.md#reconciliation). To test: stop the service mid-submission on a
non-production list, as the run sheet describes. The three cases to see are an adoption (`RECONCILED`, no resubmission), a
resubmission after the grace period (`RESUBMIT`), and, for a real crash during a POST, either one but never both.

### Several MIM job IDs for one transfer {#verify-multi-job-ids}

**Status: open. Cannot be forced; watch for it in the pilot.**

MIM returned one job ID for 33 series. If one submission returns several, all are tracked (the first in `MimJobId`,
the others in `AdditionalMimJobIds`), and the transfer finishes when every job has finished. Reconciliation adopts all
of them when each fits only this transfer; if any one is contested, none are adopted. This path has not been seen in
practice. A job ID that is already attached to another transfer fails the transfer for review, with the audit event
`MIM_JOB_ID_CONFLICT`.

During the pilot, watch the audit trail for `MIM_JOB_ID_CONFLICT` and `TRANSFER_STALLED`, and look for any transfer
with `AdditionalMimJobIds` set.

## Known behaviour

These are behaviours of the current code that are worth knowing. None is a data-safety defect under normal operation;
each says what you will see and what to do. They come from the code reviews and from writing this documentation.

### Submitting and job files

| Behaviour | Effect and what to do |
|---|---|
| `--modalities` given with only separators (for example `--modalities=;`) passes validation with zero modalities. | The job is accepted with no retrievals, selection finds nothing, and every request ends `NO_MATCH` almost at once. If a job finished instantly with nothing but `NO_MATCH`, check its `Modalities` in `mvr.Job`. |
| A job that names the clinical staging list by its `uniqueId` instead of its name is not recognised by the MOVE-from-clinical check. | It needs `Service:AllowMoveFromStaging` set to true and the ID on `Service:AllowedStagingLists`, so the risk is low. Keep MOVE disabled. |
| Row errors in the rejection report repeat the `request_id` and the raw `reference_date` text. | A submitter who puts an MRN in `request_id` will see it in the report, which every submitter can read. Tell submitters not to. See [security](security.md#accepted-risks-and-decisions). |
| If the rejection report cannot be written after the original was archived, the file is gone from Processing with no report. | The event log has the error. Look in `Archive` for `rejected_<name>`. |
| Trailing commas and spaces are removed from the format line, every `#MIM` line, comments and the header (Excel pads lines with them). | A directive value that really ends in a comma loses it. Put such a value in double quotes. |
| Extra empty fields at the end of a row are ignored only when every line from `#!MIMJOB v1` to the header has the same number of fields (how Excel saves) and the row has exactly that many. | A file typed in a text editor, or an Excel file whose top lines were later edited by hand, gets `expected N fields, found M` for a row with a trailing comma; remove the comma. An Excel-saved file later edited in a text editor can still hide a row typed with an unquoted comma when its last column is empty. The job then records a warning (audit `JOB_WARNING`) that padding was removed; quote any value that contains a comma. |
| A directive or comment that Excel split into cells at its commas is joined back with commas, spaces kept. | `--exclude-series="SAG, T1"` saved by Excel is read as `SAG, T1`, the same as in a text editor. Nothing to do. |
| `--on-row-error=skip` records skipped rows only as warnings (audit `JOB_WARNING`). | Skipped rows never appear in `requests.csv`. A warning reaches the submitter only if the file is rejected for another reason. |

### Selection and results

| Behaviour | Effect and what to do |
|---|---|
| The patient identity check runs before the exclude and study-description filters. | A series with a wrong Patient ID that would have been excluded anyway still sends the whole request to `REVIEW_REQUIRED`. Safe, but worth knowing when a request unexpectedly needs review. |
| Series with no study date (`NO_STUDY_DATE`) are listed under every request that shares the retrieval, and never trigger a review. | Check `NO_STUDY_DATE` rows in `series.csv`: a relevant series may have been skipped. |
| The whole merged window is pulled into the staging list. | See [retention](#verify-retention). Selection only controls what reaches the destination. |
| A copy is judged finished by the series count in MIM's job history, which testing showed to be partly unreliable for copies. | Spot-check a sample of copies in the MIM client during the pilot (compare series counts with `series.csv`). |
| The columns `status`, `reason`, `copy_status` and `mim_copy_job_id` are written to the result files without CSV escaping. | They are fixed codes and IDs, so this is harmless today. A future free-text reason would bypass the formula guard. |

### Cancel and stalls

| Behaviour | Effect and what to do |
|---|---|
| Cancel does not stop transfers already submitted to MIM (the MIM API has no cancel endpoint). | Their images still arrive. The result files, written at once, do not reflect them. Check the MIM client or `mvr.Transfer`. This is a recorded decision. |
| A transfer that was `UNKNOWN` when its job was cancelled, and is later put back in the queue by reconciliation, stays `PENDING`. | It is never submitted, because pending work of a cancelled job is not picked up. A `PENDING` transfer under a `CANCELLED` job is not a fault. |
| A stalled transfer becomes `FAILED` while the MIM job may still be running. | The request reports `FAILED` although data may still arrive, and a later request of the same job could queue a second copy of the same series. Verify in MIM before resubmitting. |
| Submissions are processed in job order. | A large early job is served before later small ones. |
| `Service:MaxConcurrentRetrievals` and a job's `--max-concurrent` apply to retrievals only. | Copies are limited only by `Service:MaxConcurrentCopies`. |

### Settings and operation

| Behaviour | Effect and what to do |
|---|---|
| `MimApi:LocationCacheMinutes` has no effect today. | Both callers of the location lookup ask for a fresh list (intake always, and the `locations` command), so the cache is never used. The setting is validated and harmless. |
| `Service:DefaultSource`, `Service:DefaultStagingAe` and `Service:DefaultStagingList` are not checked against their allow-lists at start-up. | If one is missing from its list, every job that omits the matching directive is rejected. Check after editing either. |
| `Service:MaxMergedWindowDays` is not compared with `Service:MaxWindowDays`. | With the defaults a single window can span 180 days, which is more than the 120-day merge limit. It is never rejected, only never merged. |
| The code defaults for `MimApi:BaseUrl` and `Service:DefaultStagingAe` are site-specific values. | A key missing from `appsettings.json` silently points at that host and AE. Keep both keys in the file. |
| Every command first reads the `Service` settings, so an invalid `Service` section blocks even `protect-token` and `locations`. | Fix the setting first. The command stops with an unhandled exception (not exit code 2). |
| `protect-token` checks the 20-character minimum before trimming, and the token is saved trimmed. | A token padded with spaces could be saved shorter than 20 characters. Paste carefully and confirm with `locations`. |
| The token file is written in place, and the cached token is dropped if the file is deleted. | A read during rotation can see a partial file; it is treated as "not sent" and retried. A deleted token file makes calls fail even though a token was cached. |
| When the certificate pin matches, every TLS error on that certificate is accepted (including host name and expiry). | That is how a pin works. Prefer installing the issuing CA instead. See [security](security.md#tls-and-certificate-pinning). |
| While any transfer is `UNKNOWN`, each tick makes nine `recent-activity` calls. | Normal; it stops when the transfer is settled. |
