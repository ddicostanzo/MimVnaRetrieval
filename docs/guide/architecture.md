# Architecture

This page is for maintainers and reviewers. It lists the components and workers, how data flows between them, the
single-instance lock, every table and column in the database, the calls made to the MIM Assistant API, and how the
settings are validated. What the engine does step by step is in [the detailed process](process.md); the access
controls are in [security and PHI](security.md); build and test instructions are in [development](development.md).

Every public and internal type and member is documented in the [API reference](api/index.html), generated from the
XML comments in the code. The vendor's specification of the MIM Assistant API (which describes MIM, not this
service) is the [MIM Assistant API (vendor specification)](../api/assistant.html).

## Overview

MimVnaRetrieval is a .NET 10 Windows service (`net10.0-windows`, framework-dependent, `win-x64`). It has no web
interface. Its inputs are `.mimjob` files in a folder; its only network peer is the MIM Assistant web API over HTTPS;
its state is a SQL Server database (schema `mvr`). MIM's own DICOM connection is the only thing that talks to the VNA.

The route a series takes has two steps, because MIM refuses a direct VNA to patient-list transfer ("Source VNA and
destination MIMpacs are incompatible"):

1. **Retrieve:** the VNA sends the series to a MIM DICOM receiver (the staging AE), which files them into its patient
   list (the staging list, normally `Clinical`).
2. **Copy:** the selected series are copied by exact SeriesInstanceUID from the staging list to the destination list.

## Components and workers

All code is in `src/MimVnaRetrieval`. Types are public unless noted.

| Component | File | Responsibility |
|---|---|---|
| `Program` and `ServiceSetup` | `Program.cs` | The entry point. If the first argument is a command it runs `Cli`; otherwise it builds the host (Windows service name `MimVnaRetrieval`), registers the two workers and calls `ServiceSetup.Configure`, which binds and validates the options, registers the singletons and sets up the named HTTP client and certificate callback. |
| `IntakeWorker` | `IntakeWorker.cs` | Background service. Inbox to Processing (stability check), then ingest: size, hash, decode, duplicate check, parse, resolve locations, plan, store (the job with its audit events, in one transaction). Rejects files with a report. |
| `Orchestrator` | `Orchestrator.cs` | Background service, the engine. One tick of eight passes: cancel, poll, reconcile, submit retrievals, select, submit copies, close requests, close jobs and write results. |
| `JobFileParser`, `JobDefinition`, `JobRow` | `JobFile.cs` | Strict UTF-8 decoding and the parser for the job file format: directives, header, rows, every validation rule and message. Pure logic. Also `KnownDirectives` (the allowed directive names) and `SelectionRules`. |
| `WindowPlanner` | `JobFile.cs` | Merges the per-request windows of one patient and modality into the smallest set of VNA retrievals. Pure logic. |
| `SelectionEngine` | `SelectionEngine.cs` | Decides, for one request, which retrieved series are copied and why (one reason code per series). Pure logic, no I/O. |
| `Repository` | `Repository.cs` | All SQL, using Dapper with parameters only. A new connection per call. Transfer state changes are compare-and-swap updates. Also defines `JobStatus`, `RequestStatus`, `TransferStatus` and the row types. |
| `MimAssistantClient` | `Mim.cs` | The HTTP client for the MIM Assistant API. Adds the bearer token, sends the transfer body without a byte order mark and with a `Request-Timeout` header, and classifies replies into a `TransferOutcome`. |
| `LocationResolver` | `Mim.cs` | Turns the names or IDs in a job file into MIM locations, from `GET search-sources` and `GET send-to-destinations`. `LocationResolver.Resolve` is public static and is what the tests exercise. |
| `FilterBuilder`, `MimTime`, `SeriesFields` | `Mim.cs` | Build the transfer bodies (series filters), format and parse MIM time stamps, and read series fields case-insensitively. |
| `ResultWriter` | `ResultWriter.cs` | Writes the two result CSVs, MRN-free, and archives the original job file. |
| `JobFileArchive` | `JobFileArchive.cs` | Moves original job files into the service-only Archive folder without ever overwriting. |
| `TokenStore`, `TokenProvider` (Security) | `Security.cs` | DPAPI storage of the MIM token and a cache that reloads it when the file changes. |
| `SingleInstanceGuard` | `SingleInstanceGuard.cs` | The SQL application lock that keeps a second instance idle. |
| `Cli` | `Cli.cs` | The commands `validate`, `protect-token`, `locations`, `status`, `cancel` and `help`. |
| `ServiceOptions`, `MimApiOptions` | `Options.cs` | The settings classes. |
| `ServiceOptionsValidator`, `MimApiOptionsValidator`, `CertificatePin` | `OptionsValidation.cs` | Startup validation of the settings and the certificate pin. |
| `RepeatedFailureLog` | `RepeatedFailureLog.cs` | Thins out repeated transient-failure warnings (logs the 1st, 2nd, 4th, 8th ... failure). |

There are exactly two long-running workers, `IntakeWorker` and `Orchestrator`. They share one `Repository`, one
`MimAssistantClient` and one `SingleInstanceGuard`. They coordinate only through SQL: intake creates jobs, requests
and `PENDING` transfers, and the orchestrator drives everything after that.

### Data flow

```mermaid
flowchart LR
    S[Submitter] -->|drops file| INB[Inbox]
    INB --> IW[IntakeWorker]
    IW --> PR[Processing]
    IW --> JP[JobFileParser and WindowPlanner]
    IW --> LR[LocationResolver]
    IW -->|job, requests, transfers| DB[(SQL Server mvr)]
    IW -->|rejected| RJ[Rejected and Archive]
    ORC[Orchestrator] <-->|state| DB
    ORC --> SE[SelectionEngine]
    ORC --> MC[MimAssistantClient]
    LR --> MC
    MC -->|HTTPS| MIM[MIM Assistant API]
    MIM -->|DICOM| VNA[VNA]
    MIM --> CL[Staging list Clinical]
    CL --> DST[Destination patient list]
    ORC --> RW[ResultWriter]
    RW --> CO[Completed]
    RW --> AR[Archive]
    TK[TokenStore and TokenProvider] --> MC
    SG[SingleInstanceGuard] -.->|lock| DB
    CLI[Cli commands] --> DB
    CLI --> MC
```

### Host and wiring

`ServiceSetup.Configure` is shared by the service host and the command-line tools:

- binds `Service` to `ServiceOptions` and `MimApi` to `MimApiOptions`, each with the validator below and
  `ValidateOnStart`;
- sets the host shutdown timeout to `MimApi:HttpTimeoutSeconds` plus 30 seconds, so a POST in flight can finish;
- registers `TokenProvider`, `Repository`, `SingleInstanceGuard`, `MimAssistantClient`, `LocationResolver` and
  `ResultWriter` as singletons;
- configures the HTTP client named `mim-assistant`: base address from `MimApi:BaseUrl` (a trailing `/` is ensured) and
  timeout `MimApi:HttpTimeoutSeconds`. A server certificate is accepted when normal Windows chain validation passes,
  or when it fails and `CertificatePin.Matches` accepts the certificate against `MimApi:TrustedCertificateThumbprint`.

## Single-instance lock

Two instances on one database would both submit the same pending transfer. `SingleInstanceGuard` prevents that:

- It holds a session-scoped SQL Server application lock, resource `MimVnaRetrieval.Engine`, mode Exclusive, with a
  lock timeout of 0 (it never waits), on its own non-pooled connection. The lock belongs to that SQL session, is
  scoped to the database, and is released when the connection drops, the process dies or the guard is disposed.
- `EnsureHeldAsync` is called at the start of every intake cycle and engine tick, and again before every POST to MIM.
  If the lock is held, an open connection is verified with `APPLOCK_MODE`; otherwise a new connection requests the lock.
  If the request is refused, the cycle is skipped.
- A second instance therefore keeps running but idle. It logs one error, `Another MimVnaRetrieval instance holds the
  engine lock for this database; this instance will stay idle.`, retries every cycle, and takes over within one poll
  of the first instance stopping (it then logs `Single-instance lock acquired; resuming work.`).
- A SQL error while checking or acquiring is logged as a warning, the old connection is discarded and the cycle skipped.
  A candidate connection that does not end up holding the lock is always closed, so a failed attempt cannot leave an
  orphaned session holding the lock.
- `sp_getapplock` and `APPLOCK_MODE` are executable by `public`, so no extra grant is needed.

The lock is a second line of defence. The first is the compare-and-swap claim of each transfer (`PENDING` to
`UNKNOWN` only if it is still `PENDING` and the job is not cancel-requested), plus a `ClaimToken` so an instance holding
an older claim of a row cannot overwrite a newer one. The transaction-scoped `MimVnaRetrieval.Claim` lock
serializes overlap checks across different transfer rows. It is released before HTTP.

## Database schema

Schema `mvr`, SQL Server 2016 or later. `sql/001_create_schema.sql` is the one-time baseline (it skips itself if the
schema exists). Apply `sql/002_hardening.sql`, `sql/003_transfer_recovery.sql` and `sql/004_attempt_ledger.sql` in order at compatibility level 130 or later. The scripts
contain or produce PHI (MRNs, UIDs, descriptions): restrict access accordingly. The service needs
`SELECT, INSERT, UPDATE` on the schema and nothing else.

Dates are `DATE` or `DATETIMEOFFSET`. Columns marked PHI hold MRNs, UIDs or free text from the images or file.

### `mvr.Job`

One row per accepted job file.

| Column | Type | Null | Meaning |
|---|---|---|---|
| `JobId` | `BIGINT IDENTITY(1,1)` | No | Primary key. The job number used in result file names (zero-padded to at least six digits). |
| `JobName` | `NVARCHAR(64)` | No | `--job-name`. |
| `Owner` | `NVARCHAR(128)` | No | `--owner`. Self-declared by the submitter. |
| `Description` | `NVARCHAR(512)` | Yes | `--description`. |
| `Protocol` | `NVARCHAR(64)` | Yes | `--protocol`. |
| `SourceFileName` | `NVARCHAR(260)` | No | The file's name in Processing (with the time prefix). |
| `ProcessingFilePath` | `NVARCHAR(400)` | No | Full path of the file. Intake skips a Processing file that has a row here. Updated to the archived path when results are written. |
| `SourceFileSha256` | `CHAR(64)` | No | Lowercase hex SHA-256 of the file. Unique: an identical file cannot be submitted twice. |
| `SourceName` | `NVARCHAR(128)` | No | The `--source` value (or the default). |
| `SourceLocationJson` | `NVARCHAR(MAX)` | No | The resolved MIM location of the VNA source, as JSON. |
| `StagingName` | `NVARCHAR(128)` | No | The `--staging-ae` value (or the default). |
| `StagingLocationJson` | `NVARCHAR(MAX)` | No | The resolved MIM receiver (staging AE) location. |
| `StagingListName` | `NVARCHAR(128)` | No | The `--staging-list` value (or the default). |
| `StagingListJson` | `NVARCHAR(MAX)` | No | The resolved staging patient list. |
| `DestinationName` | `NVARCHAR(128)` | No | The `--destination` value. |
| `DestinationJson` | `NVARCHAR(MAX)` | No | The resolved destination patient list. |
| `FinalOperation` | `VARCHAR(8)` | No | `COPY` or `MOVE` (check constraint `CK_Job_FinalOp`). |
| `WindowDays` | `INT` | No | `--window-days`. |
| `Modalities` | `NVARCHAR(128)` | No | The modalities, comma-joined. |
| `ExcludeSeries` | `NVARCHAR(2048)` | Yes | The `--exclude-series` terms, semicolon-joined. |
| `SelectionRule` | `VARCHAR(32)` | No | `ALL_MATCHES`, `CLOSEST_STUDY` or `REVIEW_IF_MULTIPLE`. |
| `MaxConcurrent` | `INT` | Yes | `--max-concurrent`, if given. |
| `RequestCount` | `INT` | No | Number of requests (rows) in the job. |
| `Status` | `VARCHAR(32)` | No | `VALIDATED`, `RUNNING`, `COMPLETED`, `COMPLETED_WITH_ISSUES` (a `FAILED` or `REVIEW_REQUIRED` request, or a copy that finished with an unlisted-series warning) or `CANCELLED` (check constraint `CK_Job_Status`, added by 002). |
| `CancelRequested` | `BIT` | No | Default 0. Set by `cancel`; applied by the engine. |
| `ResultsWritten` | `BIT` | No | Default 0. Set when the result files are written and the original is archived. |
| `CreatedAt` | `DATETIMEOFFSET` | No | Default `SYSDATETIMEOFFSET()`. |
| `StartedAt` | `DATETIMEOFFSET` | Yes | When the first transfer was claimed. |
| `CompletedAt` | `DATETIMEOFFSET` | Yes | When the job closed or was cancelled. |

### `mvr.Request`

One row per data row of the job file.

| Column | Type | Null | Meaning |
|---|---|---|---|
| `RequestPk` | `BIGINT IDENTITY(1,1)` | No | Primary key. |
| `JobId` | `BIGINT` | No | Foreign key to `mvr.Job`. |
| `RequestId` | `NVARCHAR(64)` | No | The `request_id` column. Unique within the job. |
| `LineNumber` | `INT` | No | Line of the row in the file. |
| `Mrn` | `NVARCHAR(32)` | No | The MRN (PHI). |
| `ReferenceDate` | `DATE` | No | The `reference_date`. |
| `WindowStart` | `DATE` | No | Reference date minus `--window-days`. |
| `WindowEnd` | `DATE` | No | Reference date plus `--window-days`. |
| `StudyDescriptionContains` | `NVARCHAR(128)` | Yes | The row's study description filter. |
| `Comment` | `NVARCHAR(256)` | Yes | The row's comment. |
| `Status` | `VARCHAR(32)` | No | `PENDING`, `COPYING`, `COMPLETED`, `NO_MATCH`, `REVIEW_REQUIRED`, `FAILED` or `CANCELLED` (check constraint `CK_Request_Status`, from 002). |
| `MatchedStudyCount` | `INT` | Yes | Eligible studies found; empty until selection has run. |
| `SelectedSeriesCount` | `INT` | Yes | Series chosen for copying; empty until selection has run. |
| `Message` | `NVARCHAR(1024)` | Yes | The outcome sentence shown in `requests.csv`. |
| `UpdatedAt` | `DATETIMEOFFSET` | No | Default `SYSDATETIMEOFFSET()`. |

### `mvr.Transfer`

One row per call to `POST /transfer` that the service intends to make: `RETRIEVE` or `COPY`.

| Column | Type | Null | Meaning |
|---|---|---|---|
| `TransferId` | `BIGINT IDENTITY(1,1)` | No | Primary key. |
| `JobId` | `BIGINT` | No | Foreign key to `mvr.Job`. |
| `Kind` | `VARCHAR(16)` | No | `RETRIEVE` (VNA to the receiver) or `COPY` (staging list to destination); check constraint `CK_Transfer_Kind`. |
| `RequestPk` | `BIGINT` | Yes | Foreign key to `mvr.Request`. Set on a copy to the request that queued it; empty on a retrieval (which serves several requests through `mvr.RequestRetrieval`). |
| `Mrn` | `NVARCHAR(32)` | Yes | The patient's MRN (PHI). |
| `Modality` | `VARCHAR(16)` | Yes | Retrieval only. |
| `WindowStart` | `DATE` | Yes | Retrieval only: first study date requested. |
| `WindowEnd` | `DATE` | Yes | Retrieval only: last study date requested. |
| `Status` | `VARCHAR(16)` | No | `PENDING`, `UNKNOWN`, `SUBMITTED`, `FINISHED`, `NO_SERIES`, `FAILED` or `CANCELLED` (check constraint `CK_Transfer_Status`, from 002). |
| `PayloadJson` | `NVARCHAR(MAX)` | No | The exact body sent to `POST /transfer` (PHI: it holds the MRN or the series UIDs). |
| `ExpectedSeriesCount` | `INT` | Yes | Copy only: how many series were requested. |
| `Attempts` | `INT` | No | Default 0. Submissions made (counted at the claim; given back when nothing was sent). |
| `NextAttemptAt` | `DATETIMEOFFSET` | Yes | When a retry is due. |
| `SubmittedAt` | `DATETIMEOFFSET` | Yes | When the last submission was claimed (SQL server clock). |
| `MimJobId` | `VARCHAR(64)` | Yes | The first MIM job ID. Unique where not empty (`UX_Transfer_MimJobId`). |
| `AdditionalMimJobIds` | `VARCHAR(MAX)` | Yes | Further MIM job IDs, comma-joined, when one submission returned several. Widened from `VARCHAR(1024)` by 002. |
| `MimStatus` | `VARCHAR(32)` | Yes | The last MIM status seen. |
| `LastCheckedAt` | `DATETIMEOFFSET` | Yes | When the job history was last read. |
| `CompletedAt` | `DATETIMEOFFSET` | Yes | When the transfer reached a terminal status. |
| `SeriesCount` | `INT` | Yes | Series MIM listed for the finished job(s). |
| `FailureReason` | `NVARCHAR(2048)` | Yes | Why it failed or was retried. May hold MIM error text. |
| `CreatedAt` | `DATETIMEOFFSET` | No | Default `SYSDATETIMEOFFSET()`. |
| `ClaimToken` | `UNIQUEIDENTIFIER` | Yes | Added by 002. Identifies the current submission claim; every later state change must present it. |
| `RecoveryKey` | `VARCHAR(64)` | Yes | SHA-256 of the configured endpoint and HTTP timeout on a qualified COPY claim. |
| `ReconcileAt` | `DATETIMEOFFSET` | Yes | SQL deadline fixed at claim time. |
| `NeedsReview` | `BIT` | No | Default 0. A failed transfer with possible remote effects still blocks overlapping work. |

### `mvr.TransferJobId`

Migration 003 backfills a case-insensitive unique `MimJobId` (`VARCHAR(64)`) and owning `TransferId` (`BIGINT`)
for each primary and additional ID. Acknowledgements and adoptions reserve all IDs in the transfer transaction.
The primary and comma-separated columns on `mvr.Transfer` remain the polling and reporting representation.

### Immutable attempt ledger (migration 004)

- `mvr.TransferAttempt`: one immutable armed claim, keyed by a unique `ClaimToken` and monotonically allocated
  `AttemptSequence` (gaps are allowed). Stores transfer ID, SQL armed time, exact UTF-8 payload SHA-256,
  endpoint/timeout fingerprint, and the patient-scope snapshot. The claim and this row commit together.
- `mvr.TransferAttemptEvent`: append-only observations, bindings and guarded release events, with SQL time.
  `OBSERVED` stores the classified result and complete accepted ID batch; `BOUND` records the successful
  direct or exclusive projection in the same transaction as the ID registry.
  `REVIEW_RELEASED` and `LATE_ACK_RELEASED` document operator resolution of the claim hold.
- `mvr.TransferAttemptObservedJobId`: all accepted IDs indexed by ID and claim; an observation is evidence, not
  a unique ownership assignment. The unique `mvr.TransferJobId` registry still governs projected ownership.
  An unprojected ID cannot be adopted by another attempt.

No row is retroactively manufactured for a pre-004 claim. A missing response is uncertain, not proof of non-execution.
The tables refuse UPDATE or DELETE; access remains restricted because patient scope, hashes and job IDs are sensitive.

### `mvr.RequestRetrieval`

Links each request to the retrieval(s) that serve it (one per modality, merged across requests).

| Column | Type | Null | Meaning |
|---|---|---|---|
| `RequestPk` | `BIGINT` | No | Foreign key to `mvr.Request`; part of the primary key. |
| `TransferId` | `BIGINT` | No | Foreign key to `mvr.Transfer`; part of the primary key. |

### `mvr.RetrievedSeries`

The series MIM reported for a finished retrieval (from the job history).

| Column | Type | Null | Meaning |
|---|---|---|---|
| `TransferId` | `BIGINT` | No | Foreign key to `mvr.Transfer`; part of the primary key. |
| `SeriesInstanceUid` | `VARCHAR(128)` | No | Series Instance UID (PHI); part of the primary key. |
| `StudyInstanceUid` | `VARCHAR(128)` | Yes | Study Instance UID (PHI). |
| `StudyDate` | `DATE` | Yes | Study date. |
| `StudyDateTime` | `VARCHAR(40)` | Yes | The study date and time text as MIM sent it. |
| `Modality` | `VARCHAR(16)` | Yes | Modality code. |
| `StudyDescription` | `NVARCHAR(256)` | Yes | Study Description (PHI). |
| `SeriesDescription` | `NVARCHAR(256)` | Yes | Series Description (PHI). |
| `PatientId` | `NVARCHAR(64)` | Yes | Patient ID MIM reported (PHI); compared with the MRN. |

### `mvr.RequestSeries`

The selection decision for every series a request considered.

| Column | Type | Null | Meaning |
|---|---|---|---|
| `RequestPk` | `BIGINT` | No | Foreign key to `mvr.Request`; part of the primary key. |
| `SeriesInstanceUid` | `VARCHAR(128)` | No | Series Instance UID; part of the primary key. |
| `StudyInstanceUid` | `VARCHAR(128)` | Yes | Study Instance UID. |
| `StudyDate` | `DATE` | Yes | Study date. |
| `Modality` | `VARCHAR(16)` | Yes | Modality code. |
| `StudyDescription` | `NVARCHAR(256)` | Yes | Study Description. |
| `SeriesDescription` | `NVARCHAR(256)` | Yes | Series Description. |
| `Selected` | `BIT` | No | 1 if the series is to be copied. |
| `Reason` | `VARCHAR(64)` | No | The reason code (see [selection reasons](results.md#selection-reasons)). |
| `CopyTransferId` | `BIGINT` | Yes | Foreign key to `mvr.Transfer`: the copy that carries this series. Two requests that select the same series share one copy. |

### `mvr.AuditEvent`

The audit trail. It has no foreign keys, so rows survive any clean-up of other tables. The event types are listed in
[security](security.md#audit-events).

| Column | Type | Null | Meaning |
|---|---|---|---|
| `AuditEventId` | `BIGINT IDENTITY(1,1)` | No | Primary key. |
| `EventTime` | `DATETIMEOFFSET` | No | Default `SYSDATETIMEOFFSET()`. |
| `JobId` | `BIGINT` | Yes | The job concerned, if any. |
| `TransferId` | `BIGINT` | Yes | The transfer concerned, if any. |
| `EventType` | `VARCHAR(64)` | No | The event type. |
| `Detail` | `NVARCHAR(2048)` | Yes | Free text; may include MIM error text. Truncated to 2000 characters when written. |

### `mvr.SchemaVersion`

Added by 002. Records the migrations that have been applied.

| Column | Type | Null | Meaning |
|---|---|---|---|
| `Version` | `INT` | No | Primary key (`PK_SchemaVersion`). 1 is the baseline, 2 is hardening, 3 is transfer recovery and 4 is the attempt ledger. |
| `Name` | `VARCHAR(128)` | No | The script name, for example `002_hardening`. |
| `AppliedAt` | `DATETIMEOFFSET` | No | Default `SYSDATETIMEOFFSET()`. |

### The view `mvr.vJobProgress`

An operator view of progress per job, with no MRNs. One row per job, left-joined to its requests.

| Column | Meaning |
|---|---|
| `JobId`, `JobName`, `Owner`, `DestinationName`, `Status`, `CancelRequested` | From `mvr.Job`. |
| `CreatedAt`, `StartedAt`, `CompletedAt`, `RequestCount` | From `mvr.Job`. |
| `RequestsPending`, `RequestsCopying`, `RequestsCompleted`, `RequestsNoMatch`, `RequestsReview`, `RequestsFailed`, `RequestsCancelled` | Number of the job's requests in `PENDING`, `COPYING`, `COMPLETED`, `NO_MATCH`, `REVIEW_REQUIRED`, `FAILED` and `CANCELLED`. |

### Indexes and constraints

| Table | Primary key | Foreign keys | Other indexes and constraints |
|---|---|---|---|
| `mvr.Job` | `PK_Job` (`JobId`) | none | Unique `UX_Job_Sha256` (`SourceFileSha256`); `IX_Job_Status` (`Status`); `IX_Job_ProcessingFilePath` (`ProcessingFilePath`, from 002); checks `CK_Job_FinalOp`, `CK_Job_Status` (002); defaults on `CancelRequested`, `ResultsWritten`, `CreatedAt`. |
| `mvr.Request` | `PK_Request` (`RequestPk`) | `FK_Request_Job` to `mvr.Job` | Unique `UX_Request_JobRequest` (`JobId`, `RequestId`); `IX_Request_Status` (`Status`, including `JobId`); check `CK_Request_Status` (002); default on `UpdatedAt`. |
| `mvr.Transfer` | `PK_Transfer` (`TransferId`) | `FK_Transfer_Job` to `mvr.Job`; `FK_Transfer_Request` to `mvr.Request` | Unique filtered `UX_Transfer_MimJobId` (`MimJobId` where not null); `IX_Transfer_KindStatus` (`Kind`, `Status`, including `JobId`, `NextAttemptAt`); `IX_Transfer_Job` (`JobId`, rebuilt by 002 to add `Status`); `IX_Transfer_Status` (`Status`, including `Kind`, `JobId`, `NextAttemptAt`, from 002); checks `CK_Transfer_Kind`, `CK_Transfer_Status` (002); filtered `IX_Transfer_NeedsReview` on held rows, defaults on `NeedsReview`, `Attempts` and `CreatedAt`. |
| `mvr.RequestRetrieval` | `PK_RequestRetrieval` (`RequestPk`, `TransferId`) | `FK_RR_Request`, `FK_RR_Transfer` | `IX_RR_Transfer` (`TransferId`). |
| `mvr.TransferJobId` | `PK_TransferJobId` (`MimJobId`) | `FK_TransferJobId_Transfer` | All job IDs, including split jobs. |
| `mvr.RetrievedSeries` | `PK_RetrievedSeries` (`TransferId`, `SeriesInstanceUid`) | `FK_RS_Transfer` | none. |
| `mvr.RequestSeries` | `PK_RequestSeries` (`RequestPk`, `SeriesInstanceUid`) | `FK_ReqS_Request`, `FK_ReqS_Transfer` (on `CopyTransferId`) | `IX_ReqS_CopyTransfer` (`CopyTransferId`, including `SeriesInstanceUid`). |
| `mvr.AuditEvent` | `PK_AuditEvent` (`AuditEventId`) | none | `IX_Audit_Job` (`JobId`, `EventTime`); default on `EventTime`. |
| `mvr.SchemaVersion` | `PK_SchemaVersion` (`Version`) | none | default on `AppliedAt`. |

Notes:

- The unique ID registry and the primary ID index detect a MIM job ID returned for two transfers (SQL error 2601 or 2627),
  which the engine turns into `FAILED` plus the audit event `MIM_JOB_ID_CONFLICT`.
- 001 runs in one transaction and, if schema `mvr` already exists, switches itself off with a notice, so it is safe to run
  by mistake. 002 guards every change (`IF NOT EXISTS`, column and index checks) and records itself in
  `mvr.SchemaVersion`. The `CHECK` constraints are added `WITH CHECK`: a row with an unexpected status makes that
  step fail, which is deliberate.
- All SQL is constant text with parameters. String parameters compared with `VARCHAR` and `CHAR` columns are sent as
  ANSI so indexes stay usable.

## MIM Assistant API calls

The service uses five endpoints of the MIM Assistant API (version 7.4), all relative to `MimApi:BaseUrl`. Every call
carries `Authorization: Bearer <token>` and `Accept: application/json`. The other endpoints in the
[MIM Assistant API (vendor specification)](../api/assistant.html) (`/run`, `/rules`, `/flags`, `/queues`, the
priority endpoints and so on) are not used.

| Call | Used by | Purpose |
|---|---|---|
| `GET search-sources` | `LocationResolver` (intake, `validate --resolve`, `locations`) | The locations MIM can query: the VNA source (DCM) and the staging list (RPL). |
| `GET send-to-destinations` | `LocationResolver` | The locations MIM can send to: the staging AE (DCM) and the destination patient list (RPL). |
| `POST transfer` | `Orchestrator` (retrievals and copies) | Starts a transfer. Returns an acknowledgement with one or more job IDs. |
| `GET job-history/<jobId>` | `Orchestrator` (polling) | The status, failure reason, series list and times of one MIM job. HTTP 404 means MIM no longer has it. |
| `GET recent-activity/<status>?updated-since=<time>` | `Orchestrator` (exclusive COPY recovery only) | Jobs updated since a time, with a given status. The time is sent as `yyyy-MM-ddTHH:mm:ss.fff+hhmm`, URL-escaped. |

### The transfer body

`POST transfer` is sent as JSON, UTF-8 **without** a byte order mark (a BOM makes MIM reply `NO_PAYLOAD`), with a
`Request-Timeout` header in **seconds** (`MimApi:RequestTimeoutSeconds`; MIM treats the number as seconds).

| Part | Retrieval (step 1) | Copy (step 2) |
|---|---|---|
| `seriesToMove.seriesFilter` | A group joined with `AND`: Patient ID `IS` the MRN, Modality `IS` the modality, Study Date `IS_GREATER_THAN_OR_EQUAL_TO` the window start and `IS_LESS_THAN_OR_EQUAL_TO` the window end (as `yyyyMMdd`). | One filter, SeriesInstanceUID `IS` the UID (`AND` group), or several joined with `OR` when `Service:MaxSeriesPerCopyRequest` is above 1. |
| `seriesToMove.dataLocationIdentifier` | The resolved VNA source (DCM). | The resolved staging list (RPL), with its full identifier. |
| `destination` | The resolved staging AE (DCM). | The destination patient list by server ID and patient list name, with the `uniqueId` removed (a list identified by `uniqueId` and type alone returned `NO_SERIES` in testing). |
| `type` | `COPY` | The job's `--final-op`: `COPY` or `MOVE`. |

A filter on the Series Instance UID alone against the VNA hung in testing, so VNA queries always include Patient ID,
modality and study date.

### How replies are classified

`MimAssistantClient.TransferAsync` maps every outcome to a `TransferOutcome`, which the engine acts on (see
[the process](process.md#submit-pass-4-for-retrievals-pass-6-for-copies)):

| Reply | Outcome | Notes |
|---|---|---|
| 2xx with `acknowledged` true and distinct job IDs, each non-empty, at most 64 characters, without padding or commas | `Accepted` | The IDs are stored. |
| 2xx with anything else (no acknowledgement, no IDs, an unusable ID, unreadable body) | `Uncertain` | Codes `UNEXPECTED_RESPONSE` or `UNEXPECTED_JOB_ID`. |
| The token file is missing, unreadable or undecryptable | `NotSent` | Code `TOKEN_UNAVAILABLE`. Nothing was sent. |
| HTTP 401 or 403 | `NotSent` | The token is expired, revoked or lacks the `assistant` capability. |
| HTTP 429 with no MIM error code | `NotSent` | MIM is throttling. |
| No response within the HTTP timeout, or a network error | `Uncertain` | Codes `CLIENT_TIMEOUT` or `HTTP_ERROR`. |
| HTTP 408 with any body | `Uncertain` | MIM may or may not have created a job. |
| HTTP 400 with MIM error code `NO_SERIES` | `NoSeries` | Nothing matched. Comes back immediately. |
| MIM error code `FORWARD_TIME_OUT` | `Uncertain` | Does not prove whether a job was created. |
| Any other reply with a status of 500 or more | `Uncertain` | |
| Anything else (other 4xx, other MIM error codes) | `Rejected` | Permanent. |

Other calls (`GET`) throw a `MimApiException` on a non-success status (carrying the MIM error code and the body
length), or with code `BAD_JSON` or `EMPTY` for an unreadable or empty body. No message, from `POST /transfer` or a
`GET`, carries body text, including MIM's `userFriendlyMessage`: MIM could echo values from the filter, and these
messages are logged and stored. The engine treats
network errors and `MimApiException` as transient while polling. An incomplete recovery scan leads to review.

## Options validation

`ServiceOptionsValidator` and `MimApiOptionsValidator` run at start-up (`ValidateOnStart`) in the service host; the commands check `Service` settings when they start and
`MimApi` settings only when used (see the [operator guide](operator-guide.md#command-line-commands)). They collect **every** problem rather than stopping at the first, and a failure stops the service with a message
such as `Service:MaxConcurrentRetrievals must be at least 1 (is 0).` in the event log or on the console.

| Rule | Settings |
|---|---|
| At least 1 | `Service:FilePollSeconds`, `Service:EnginePollSeconds`, `Service:MaxConcurrentRetrievals`, `Service:MaxConcurrentCopies`, `Service:MaxMergedWindowDays`, `Service:MaxRowsPerJob`, `Service:MaxSeriesPerCopyRequest`, `Service:MaxSubmitAttempts`, `Service:ReconcileGraceMinutes`, `Service:CopyNoSeriesRetryMinutes`, `Service:RetrievalStallMinutes`, `Service:CopyStallMinutes`, `MimApi:RequestTimeoutSeconds` |
| At least 0 | `Service:FileStableSeconds`, `MimApi:LocationCacheMinutes` |
| 0 to 3650 | `Service:MaxWindowDays` |
| All set and five different folders (full paths, case ignored) | `Service:InboxPath`, `Service:ProcessingPath`, `Service:CompletedPath`, `Service:RejectedPath`, `Service:ArchivePath` |
| Starts with `.` | `Service:JobFileExtension` |
| At least one non-blank entry (an empty list would reject every job) | `Service:AllowedSources`, `Service:AllowedStagingAes`, `Service:AllowedStagingLists`, `Service:AllowedDestinations` |
| Absolute https URL | `MimApi:BaseUrl` |
| Non-blank | `MimApi:TokenFile` |
| Strictly greater than `MimApi:RequestTimeoutSeconds` | `MimApi:HttpTimeoutSeconds` |
| When non-blank, 64 hex digits (SHA-256) or 40 (SHA-1), spaces and colons ignored | `MimApi:TrustedCertificateThumbprint` |

Not validated at start-up: whether the data folders exist (checked by `IntakeWorker`, which throws and stops the host if
one is missing), whether `Service:DefaultSource`, `Service:DefaultStagingAe` and `Service:DefaultStagingList` are on their
allow-lists (a mismatch rejects every job that omits the directive), and any relation between
`Service:MaxMergedWindowDays` and `Service:MaxWindowDays`. See [known behaviour](known-limitations.md#known-behaviour).
The full settings list is in the [operator guide](operator-guide.md#settings).
