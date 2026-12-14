# Security and PHI

This page is for reviewers (IRB, compliance, the MIM administrator) and operators. It shows where protected health
information (PHI) enters the service, where it is stored and where it leaves, which folders are protected and how, how
the MIM token and the TLS connection are handled, what is logged, every audit event, and the risks that were
accepted and the decisions behind them.

The service handles identified data: job files contain MRNs, and the database holds MRNs and DICOM UIDs. It copies
identified imaging into research patient lists. Confirm that the IRB protocol covers this.

Related pages: [operator guide](operator-guide.md) (install and share), [architecture](architecture.md) (schema),
[known limitations](known-limitations.md). The decisions are recorded in the
[repository review](../review/2026-12-03-repo-review.md) and the [code review](../review/2026-12-03-code-review.md).

## PHI flow

```mermaid
flowchart TD
    A["Submitter writes a job file with MRNs"] -->|SMB, write only| B["Inbox"]
    B -->|moved by the service| C["Processing (file with MRNs)"]
    C -->|parsed and stored| D[("mvr database: MRNs, UIDs, descriptions")]
    D -->|MRN in the query, HTTPS| E["MIM Assistant API"]
    E -->|DICOM, between MIM and the VNA| F["VNA"]
    E -->|images| G["Staging list and destination list"]
    D -->|MRN-free rows| H["Completed (result CSVs, no MRNs)"]
    C -->|rejected, or results written| I["Archive (original file, service only)"]
    C -->|rejected| J["Rejected (error report, no MRNs)"]
    D -.->|IDs, file names, some MIM error text| K["Windows event log"]
    D -.->|audit rows| L["mvr.AuditEvent"]
```

Where PHI enters, is stored and leaves:

| Place | What it holds | Who can read it |
|---|---|---|
| Job file (submitter's own copy) | MRNs, reference dates, study filters, comments | The submitter. Keep it under the same rules as any patient list. |
| `Inbox` | The dropped job file until the service moves it (seconds) | Submitters can write but not list or read. Administrators, SYSTEM and the service account. |
| `Processing` | Job files being ingested, and those of running jobs | Administrators, SYSTEM and the service account only. |
| `Archive` | Original job files after rejection or once results are written | Administrators, SYSTEM and the service account only. |
| `mvr` database | MRNs (`mvr.Request`, `mvr.Transfer`), the exact bodies sent to MIM (`mvr.Transfer.PayloadJson`: MRN or series UIDs), UIDs, Patient IDs, study and series descriptions | The service account, and operators granted `SELECT`. Treat the database as PHI. |
| MIM | The retrieved images in the staging list, and the selected series in the destination list | MIM users with rights to those lists. This is the purpose of the service. |
| `Completed` | Result CSVs: reference dates and windows, study dates, Study and Series Instance UIDs, descriptions, request IDs, status messages. **No MRNs.** | The submitter group (read). |
| `Rejected` | Error reports for rejected files. They avoid patient identifiers, but repeat `request_id` and the raw `reference_date` text of a bad row. | The submitter group (read). |
| Windows event log | Job, request, transfer and MIM job IDs, job names, file names, and some MIM error text. No MRNs by design. | Whoever can read the Application log. It is often forwarded. |
| `mvr.AuditEvent` | Event types with details such as owner, destination, MIM job IDs and MIM error text, and skipped-row warnings (`request_id`, raw `reference_date`) | The service account and operators granted `SELECT`. |
| This documentation | No PHI. Examples use made-up MRNs that start with `SYNTH` and the reserved sample UID root. Tests scan the sources and the generated pages. | See below. |

The result CSVs leave MRNs out on purpose: the submitter joins them to their own file on `request_id`. They still carry
dates and UIDs, so they are research data, not anonymous data. A value that begins with `=`, `+`, `-`, `@`, a tab or a
carriage return is prefixed with an apostrophe so a spreadsheet does not run it as a formula.

## Folder and docs ACLs

`deploy/install-service.ps1` creates every folder and sets its permissions. The service never creates a data folder
itself, because a folder made at run time would inherit the volume's default (usually broad) access; it refuses to
start if one is missing. Accounts are given by well-known SID so the script works on any Windows language:
`*S-1-5-32-544` is Administrators and `*S-1-5-18` is SYSTEM. Every grant is `(OI)(CI)` so files inherit it, and
inheritance is removed first (`/inheritance:r`).

| Folder | Administrators and SYSTEM | Service account | Submitter group |
|---|---|---|---|
| `Inbox` | Full | Modify | Write (can add files, cannot list or read) |
| `Processing` | Full | Modify | none |
| `Completed` | Full | Modify | Read and execute |
| `Rejected` | Full | Modify | Read and execute |
| `Archive` | Full | Modify | none |
| `Secrets` | Full | Read | none |
| `DataRoot\Docs` (user documentation) | Full | Read | Read and execute |
| `InstallDir\docs` (staff documentation) | Full | Read | none |

Notes:

- **Submitters have no access to `Processing`, `Archive` or `Secrets`.** Original job files never go to `Completed` or
  `Rejected`. An earlier version put them there; the script warns about any `*.mimjob` it finds in those two folders and
  prints the `Move-Item` command, but does not move them.
- **A previous service account or submitter group.** `/grant:r` replaces only the entries of the accounts it names,
  so after a change of account the previous one would keep its access. The script removes it when it is named in
  `-RemovePrincipal` (`icacls /remove:g ... /T` on the data folders and `Secrets`), and warns when the service account
  changed and the previous one was not named. See
  [changing the service account or submitter group](operator-guide.md#changing-the-service-account-or-submitter-group).
- **The documentation folders.** `DataRoot\Docs` holds the user pages; submitters get read and execute only.
  `InstallDir\docs` holds this staff site; no Users access, because `Program Files` would otherwise let Users read it.
  The script resets each documentation folder with `icacls /reset` first (which drops any explicit entry added by hand,
  for example a Users grant on a folder that already existed), then removes inheritance and grants only the principals above.
  It sets the ACL **before** copying, so copied files inherit it, and it replaces the folder's contents without
  deleting the folder, so the ACL stays. It refuses to empty any folder whose name is not `docs`, and uses literal paths
  so a `[` in a path cannot act as a wildcard.
- Generated pages hold no PHI, so `DataRoot\Docs` does not add a PHI surface. It is separate from the data folders so
  that sharing the user pages never needs wider access to them.
- The data folders are set with `/inheritance:r` and `/grant:r`, without a reset: an explicit entry that someone added by
  hand to a data folder survives a re-run. Review these folders' permissions after any manual change.
- The docs ACL and copy logic is in `deploy/MimVnaInstall.psm1` and is covered by Pester tests; no test touches a real ACL.
- Creating the SMB share is a manual step (see the [operator guide](operator-guide.md#the-manual-smb-share-step)).
  Share permissions do not widen NTFS access.

## Token storage

The MIM Assistant bearer token is stored on the server with the Windows Data Protection API (DPAPI) in the
`LocalMachine` scope, with an application-specific entropy value, at `MimApi:TokenFile` (default
`DataRoot\Secrets\mim-assistant-token.bin`).

- It can be decrypted only on the machine that wrote it, but by **any** process on that machine that can read the file.
  The file is therefore protected by the `Secrets` ACL above: Administrators, SYSTEM and the service account only.
- `protect-token` reads the token with hidden input and never echoes or logs it. It refuses fewer than 20 characters.
  It does not create the folder: a new folder would inherit the volume's default ACL.
- The token is never written to the database, the audit trail or the event log. The service re-reads the file when its
  last-write time changes, so rotation needs no restart (see [token rotation](operator-guide.md#token-rotation)).
- The token needs only the **assistant** capability. MIM tokens expire (the minimum lifetime is one day), so plan the
  rotation.
- A missing or unreadable token never fails transfers: nothing is sent, the transfer goes back to the queue without using
  an attempt, and submissions pause for 5 minutes.

## TLS and certificate pinning

`MimApi:BaseUrl` must be an `https` URL. The service uses normal Windows certificate validation. If MIM's certificate
is not trusted (self-signed or an internal CA), the preferred fix is to install the issuing CA in the machine's Trusted
Root store.

As a fallback, `MimApi:TrustedCertificateThumbprint` pins one certificate. The pin is consulted only when normal
validation fails, and it compares the SHA-256 hash of the presented certificate (64 hex digits; a legacy 40-digit
SHA-1 thumbprint is still accepted). Validation is never turned off. Be aware that when the thumbprint **matches**, every
TLS error on that certificate is accepted, including a host-name mismatch and an expired certificate. That is how a pin
works: pinning trades chain validation for an exact match. SQL Server connections should keep `Encrypt=true` and
`TrustServerCertificate=false`, as shipped.

## Event log

Source `MimVnaRetrieval` in the Windows Application log. Messages use job IDs, request IDs, transfer IDs and MIM job
IDs, not MRNs. They also contain:

- job names and file names as the submitters wrote them (a submitter could put an identifier in a file name);
- for MIM API errors, MIM's error code and the length of its reply. The reply text itself, including MIM's
  `userFriendlyMessage`, is never logged or stored, because MIM could echo values from the filter;
- the paths of the data folders.

A rejected file leaves only a line such as `Rejected <file>; see <file>.errors.txt.` in the log: the reasons are in the
report. Exception details for an unexpected error on a file are in the log, and are deliberately kept out of the
submitter-visible report. If the log is forwarded to another system, treat it as sensitive.

## Audit events

`mvr.AuditEvent` records what the service did and who asked. The table below lists every event type the code can write.
Each row has a job ID, and a transfer ID where one applies; `Detail` is free text up to 2000 characters.

| Event type | Written by | When and what the detail holds |
|---|---|---|
| `JOB_ACCEPTED` | `Repository.CreateJobAsync`, in the same SQL transaction that stores the job | The number of requests and retrievals, the destination and the owner. |
| `JOB_WARNING` | `Repository.CreateJobAsync`, once per parse warning, in the same SQL transaction that stores the job | The warning text (for example a skipped row, an exclude term with `#`, or a lowered `--max-concurrent`). |
| `CANCEL_REQUESTED` | `Repository.RequestCancelAsync`, in the same SQL statement that sets the flag | `Requested by DOMAIN\user`: the Windows account that ran `cancel`. Only written if the job was active. |
| `JOB_CANCELLED` | `Orchestrator`, when it applies a cancellation | That pending work was cancelled and submitted transfers continue to completion. |
| `JOB_COMPLETED` | `Orchestrator`, when a job closes (`JOB_` plus the job status) | The request counts per status. No copy finished with an unlisted-series warning, so there is no `UNLISTED_COPIES` entry. |
| `JOB_COMPLETED_WITH_ISSUES` | `Orchestrator`, when a job closes with a `FAILED` or `REVIEW_REQUIRED` request, or with at least one copy that finished with an unlisted-series warning | The request counts per status, then `UNLISTED_COPIES=n` (only when n is above 0): the number of copy transfers that finished with the warning. A copy shared by several requests counts once. |
| `SUBMIT_UNCERTAIN` | `Orchestrator`, after a POST with an unclear outcome | MIM's error code and message, or the client error. |
| `TRANSFER_REJECTED` | `Orchestrator`, when MIM rejects a POST | The MIM error code and message. The transfer is `FAILED` and never retried. |
| `RECONCILED` | `Orchestrator`, when an uncertain transfer adopts MIM job(s) | The adopted MIM job IDs. |
| `RESUBMIT` | `Orchestrator`, when no MIM job was found and the transfer goes back in the queue | The attempt number and the grace period. |
| `TRANSFER_FAILED` | `Orchestrator`, in four cases: a MIM job failed; a copy finished but its job history lists none of the requested series; an uncertain transfer had only unattributed candidate jobs past the stall limit; an uncertain transfer used all its attempts | MIM's failure reasons, or the explanation. |
| `TRANSFER_STALLED` | `Orchestrator`, when a submitted transfer is still unfinished after the stall limit | The MIM status and the minutes elapsed. |
| `COPY_SERIES_UNLISTED` | `Orchestrator`, when a copy finishes in MIM but its job history leaves out some requested series | How many series were listed and requested, and the unlisted ones by count and modality (no UIDs). The transfer is `FINISHED`. |
| `MIM_JOB_ID_CONFLICT` | `Orchestrator`, when MIM returns a job ID another transfer already tracks | The job ID and a note that the transfer was not resubmitted. |

`JOB_ACCEPTED`, `JOB_WARNING`, `JOB_CANCELLED`, `JOB_COMPLETED`, `JOB_COMPLETED_WITH_ISSUES`, `RECONCILED`, `RESUBMIT`,
`TRANSFER_FAILED`, `TRANSFER_STALLED` and `COPY_SERIES_UNLISTED` are written in the same SQL transaction as the change
they record, so neither exists without the other.

`TRANSFER_REJECTED` and `MIM_JOB_ID_CONFLICT` are deliberately **not** in a transaction with the `FAILED` mark they
record. MIM has already answered, and a transfer left `UNKNOWN` by a rolled-back mark could be submitted again. The
mark is committed first; the event is written straight after it in the same SQL batch, and only when the mark was
applied. If writing the event fails, the transfer is `FAILED` without its event: the reason is still in the transfer's
`FailureReason`, and the error is in the service log.

`CANCEL_REQUESTED` is written in the same SQL batch as the flag, straight after it. `SUBMIT_UNCERTAIN` records no
change of its own: the transfer was already marked `UNKNOWN` before the POST.

How these events are found: the literals passed to `AuditAsync`, the event type inside each SQL statement that
inserts into `mvr.AuditEvent` (such as `CANCEL_REQUESTED` and `JOB_ACCEPTED`), and `JOB_` plus a terminal job status
as the engine builds it. Of the three terminal job statuses, only `COMPLETED` and `COMPLETED_WITH_ISSUES` go through
that path; `JOB_CANCELLED` is a literal in the SQL that applies the cancellation (a cancelled job is no longer active,
so it is never closed by the same path).

What is **not** audited in `mvr.AuditEvent`: files that are rejected before a job exists (the record is the event log
line, the report in `Rejected` and the original in `Archive`), and the retrieval and copy work itself (that is the
`mvr.Transfer` table).

Useful queries:

```sql
SELECT EventTime, TransferId, EventType, Detail FROM mvr.AuditEvent WHERE JobId = @JobId ORDER BY EventTime;
SELECT EventTime, JobId, Detail FROM mvr.AuditEvent WHERE EventType = 'CANCEL_REQUESTED' ORDER BY EventTime DESC;
```

## Accepted risks and decisions

Decisions are those of the project owner on 2026-12-04, unless stated otherwise.

| Topic | Decision or risk | Notes |
|---|---|---|
| Inbox overwrite | **Accepted.** Submitters can overwrite another submitter's file during the stability window (they hold write on `Inbox`). | Revisit if the submitter group grows beyond a small trusted team. |
| Who may cancel | **Kept.** Anyone with the SQL rights can cancel any job. Who did it is recorded as `CANCEL_REQUESTED`. | Grant `UPDATE` on `mvr.Job` and `INSERT` on `mvr.AuditEvent` to operators only. |
| Results after a cancel | **Kept.** Results are written without waiting for in-flight transfers. | If this causes problems, file a hardening item to wait for in-flight transfers before writing results. |
| Event rules on the receiver AE | **Resolved.** The rules fire only on simulation series with a number such as `1.1`; diagnostic imaging does not trigger them. | Residual risk and the remedy are in [known limitations](known-limitations.md#verify-event-rules). |
| Retention in Clinical | **Resolved.** MIM Clinical's regular purge removes copied studies. | Limit the rights to operators. See [known limitations](known-limitations.md#verify-retention). |
| Clinical exposure | By design, the whole retrieved window lands in the staging list (Clinical), including series that are later excluded or not selected. | Clinical users can see them until the purge. |
| Missing Patient ID, MRN case, no Study UID | **Changed.** A missing Patient ID is treated like a mismatch (review); MRN letter case is ignored everywhere; a series without a Study Instance UID sends the request to review. | Reasons `MISSING_PATIENT_ID`, `PATIENT_ID_MISMATCH`, `REVIEW_NO_STUDY_UID`. |
| Patient ID check | The check catches the archive returning a different patient than requested. It cannot catch a wrong MRN typed in the job file. | Submitters must check their MRNs. |
| Results readable by the whole group | Every member of the submitter group can read every result file (study dates, UIDs, descriptions, no MRNs). | Not changed. The review suggested per-protocol folders. |
| Rejected reports | The reports avoid patient identifiers but repeat the `request_id` and the raw `reference_date` text of a bad row, and the group can read them. | Tell submitters not to put MRNs in `request_id`. |
| `--owner` | The owner in the audit trail is whatever the submitter wrote; it is not verified. | `CANCEL_REQUESTED` records the real Windows account. |
| Token file | DPAPI `LocalMachine`: any process on the machine that can read the file can decrypt it. | Protected by the `Secrets` ACL. |
| Certificate pin | A matching pin accepts every TLS error on that certificate. | Prefer installing the issuing CA. |
| Event log content | File names and some MIM error text can appear in it. | Treat a forwarded log as sensitive. |
| Retention of service data | The service never deletes job files, archives, result files or database rows. | Set retention periods for them according to the IRB protocol. |
| Identified data in research lists | Copies to research lists are identified PHI. | Confirm that the IRB protocol covers identified imaging, or plan de-identification downstream. |

Other protections in place: all SQL is parameterised constant text; job files are decoded strictly and limited to 10 MB
and 2,000 rows (by default); destinations, sources and staging locations must be on allow-lists; `MOVE` is disabled by
default and always refused from the clinical staging list; one engine per database; and every transfer state change,
and a job's close and cancellation, is a compare-and-swap in SQL.
