# Operator guide

This page is for the administrators who install and run the service: install, upgrade, the manual share step,
token rotation, every command-line command, status and cancel, monitoring, troubleshooting, and every setting.
Submitters do not need it; they have the [submitter guide](submitter-guide.md).

For what the service does at each step see [the detailed process](process.md); for tables, columns and MIM calls see
[the architecture](architecture.md). Known weak spots are in [known limitations](known-limitations.md), and the
access controls are in [security and PHI](security.md).

## What you are installing

A Windows service (`MimVnaRetrieval`) that reads `.mimjob` files from an Inbox folder and asks MIM, through the MIM
Assistant web API, to retrieve imaging from the VNA and copy chosen series into a MIM patient list. All state is kept
in a SQL Server database (schema `mvr`), so the service can stop and start at any point.

Prerequisites:

- Windows Server and the .NET 10 runtime. The build is framework-dependent for `win-x64`.
- SQL Server reachable from the service account with Windows authentication.
- A service account. A group managed service account (gMSA) is preferred. The account needs the **Log on as a
  service** right: `sc.exe` does not grant it, and this applies to a gMSA too.
- A MIM Assistant web token with the **assistant** capability (in MIM: gear icon, then Web Token Generator).
- An AD group for the submitters (used for `-SubmitterGroup`).
- To build: the .NET 10 SDK (see [development](development.md)).

## Install, step by step

Run these on a build machine, then on the server. The install script needs an elevated PowerShell
(`#Requires -RunAsAdministrator`) and runs under Windows PowerShell 5.1 and PowerShell 7.

1. **Publish the service.**

   ```powershell
   dotnet publish .\src\MimVnaRetrieval -c Release -o .\publish
   ```

2. **Build the documentation.** This produces `artifacts\docs\user` (for submitters) and `artifacts\docs\staff`
   (this site).

   ```powershell
   dotnet run --project tools/DocsBuilder -- --out artifacts/docs
   ```

3. **Create the database.** Create an empty database, for example `MimVnaRetrieval`, then run the four scripts in
   order. `001_create_schema.sql` is a one-time baseline (it skips itself if schema `mvr` already exists);
   `002_hardening.sql`, `003_transfer_recovery.sql` and `004_attempt_ledger.sql` are safe to re-run. Use compatibility level 130 or later.

   ```powershell
   sqlcmd -S <server> -d MimVnaRetrieval -i sql\001_create_schema.sql
   sqlcmd -S <server> -d MimVnaRetrieval -b -i sql\002_hardening.sql
   sqlcmd -S <server> -d MimVnaRetrieval -b -i sql\003_transfer_recovery.sql
   sqlcmd -S <server> -d MimVnaRetrieval -b -i sql\004_attempt_ledger.sql
   ```

   Then grant the service account access. The service needs no `DELETE` and no DDL rights:

   ```sql
   CREATE LOGIN [<DOMAIN>\<service account>] FROM WINDOWS;  -- in master, if the login does not exist
   CREATE USER [<DOMAIN>\<service account>] FOR LOGIN [<DOMAIN>\<service account>];
   GRANT SELECT, INSERT, UPDATE ON SCHEMA::mvr TO [<DOMAIN>\<service account>];
   ```

   The single-instance lock (`sp_getapplock`) needs no extra grant. Operators who run `status` or `cancel` need
   `SELECT` on schema `mvr`, plus `UPDATE` on `mvr.Job` and `INSERT` on `mvr.AuditEvent` for `cancel`. They need a
   login and a database user too, created the same way.

4. **Run the install script** from the repository, on the server, as an administrator. The service is stopped
   while files are copied, and the script does not start it again. Keep the repository copy, the publish folder and
   the docs folder **outside `-DataRoot`**: `DataRoot\Docs` would be the repository's own `docs` folder, and the
   repository files would sit on the submitters' share. The script refuses to run from inside `-DataRoot`.

   ```powershell
   .\deploy\install-service.ps1 -PublishDir .\publish -ServiceAccount '<DOMAIN>\<gMSA>$' `
       -GroupManagedServiceAccount -SubmitterGroup '<DOMAIN>\<submitter group>' `
       -DocsDir .\artifacts\docs -DataRoot 'D:\MimVnaRetrieval'
   ```

   | Parameter | Meaning |
   |---|---|
   | `-PublishDir` | Required. The `dotnet publish` output. |
   | `-ServiceAccount` | Required. `DOMAIN\name`; a gMSA name ends in `$`. Checked before anything changes. |
   | `-GroupManagedServiceAccount` | The account is a gMSA, so no password is needed. Without it you are prompted for a password. |
   | `-SubmitterGroup` | AD group that may drop files and read results. Checked before anything changes. **Required with `-DocsDir`.** |
   | `-DocsDir` | The built `artifacts\docs` folder. Must contain `user\index.html` and `staff\index.html`; otherwise the script stops before changing anything. |
   | `-InstallDir` | Where the service is installed. Default `C:\Program Files\MimVnaRetrieval`. |
   | `-DataRoot` | Parent of the data folders. Default `D:\MimVnaRetrieval`. |
   | `-RemovePrincipal` | Optional, one or more. A previous service account or submitter group whose access to the data folders and `Secrets` is removed. See [changing the service account or submitter group](#changing-the-service-account-or-submitter-group). |

   What the script does, in order:

   - checks that `-ServiceAccount` and `-SubmitterGroup` resolve to accounts, that the repository, `-PublishDir`
     and `-DocsDir` are outside `-DataRoot`, and that `-DocsDir` and `-SubmitterGroup` are valid together,
     **before** stopping the service or copying anything. With `-DocsDir` it
     also refuses an `-InstallDir` and `-DataRoot` whose docs folders overlap (for example the same folder), because the
     staff pages would replace the submitters' pages;
   - stops an existing service, then copies the publish folder to `-InstallDir`. An existing `appsettings.json` is kept;
   - creates `Inbox`, `Processing`, `Completed`, `Rejected`, `Archive` and `Secrets` under `-DataRoot`, removes
     inherited permissions, and grants the submitter group write on `Inbox` and read on `Completed` and `Rejected`
     only. It warns about original `.mimjob` files left in `Completed` or `Rejected` by earlier versions;
   - with `-RemovePrincipal`: removes every grant of those accounts from the data folders, `Secrets` and the files in
     them. Each name must resolve, and none may be the new service account, the new submitter group,
     Administrators or SYSTEM; this is checked before anything changes;
   - writes the five folder paths and `MimApi:TokenFile` into the installed `appsettings.json`. Only those keys are
     rewritten, and `ArchivePath` is added if the file predates it;
   - registers the Event Log source `MimVnaRetrieval` and creates the service (delayed automatic start), or on a
     re-run applies a changed gMSA. For a password-based account it only warns that the account differs. If the
     account changed and the previous one is not in `-RemovePrincipal`, it warns that the previous one still has
     access;
   - sets the service to restart after a failure (after 1 minute, 1 minute and 5 minutes; the counter resets after one
     day);
   - last, with `-DocsDir`: deploys `user\` to `DataRoot\Docs` and `staff\` to `InstallDir\docs`, each with its own
     locked-down ACL (see [folder and docs ACLs](security.md#folder-and-docs-acls)). If this step fails the service is
     already installed, so the script prints a warning instead of stopping; fix the cause and re-run. Without
     `-DocsDir` it prints a warning that the docs were not deployed;
   - stops on any other failed `icacls` or `sc.exe` step.

   The script and its helper module stay ASCII so they parse under Windows PowerShell 5.1.

5. **Edit `appsettings.json`** in the install folder: set `ConnectionStrings:MimVna` (server and database, Windows
   authentication, `Encrypt=true`), check the allow-lists, and, if the MIM server certificate is not trusted, see
   [TLS](#tls). The full list is in the [settings table](#settings). Settings are checked at startup: a bad value
   stops the service (or any command) with a message naming the setting.

6. **Store the MIM token** (input is hidden). Run it as an administrator on this server:

   ```powershell
   & 'C:\Program Files\MimVnaRetrieval\MimVnaRetrieval.exe' protect-token
   ```

7. **Check connectivity**, then start the service:

   ```powershell
   & 'C:\Program Files\MimVnaRetrieval\MimVnaRetrieval.exe' locations
   Start-Service MimVnaRetrieval
   ```

   `locations` lists the MIM search sources and send-to destinations. Confirm that the names and IDs in the
   allow-lists appear there.

8. **Create the SMB share** (a manual step, see the next section) so submitters can reach the Inbox, the results and
   the user documentation.

9. **Check the service came up.** The Application event log should show `Intake watching ... for *.mimjob` from source
   `MimVnaRetrieval`. If the log says `Data folder(s) missing`, a folder named in `Service:*Path` does not exist.
   The service never creates data folders itself: a folder created at run time would inherit the volume's default,
   usually broad, permissions.

## The manual SMB share step

The install script never creates the share. After installing with `-DocsDir`:

1. Share the **DataRoot** folder (default `D:\MimVnaRetrieval`) over SMB. For example:

   ```powershell
   New-SmbShare -Name MimVna -Path 'D:\MimVnaRetrieval' -FullAccess 'BUILTIN\Administrators' `
       -ChangeAccess '<DOMAIN>\<submitter group>'
   ```

2. Leave the NTFS permissions the install script set. Share permissions only open the door; the folder ACLs decide
   what a submitter can do: write (not list) in `Inbox`, read in `Completed`, `Rejected` and `Docs`, and nothing in
   `Processing`, `Archive` or `Secrets`.
3. Tell the submitters to open `\\<server>\<share>\Docs\index.html` in Edge or Chrome, and to use
   `\\<server>\<share>\Inbox`, `\\<server>\<share>\Completed` and `\\<server>\<share>\Rejected`. The user pages
   write these paths with placeholders, so give the submitters the real server and share name.

`DataRoot\Docs` is the folder submitters open: its ACL gives the submitter group read and execute only.

Notes:

- Sharing `DataRoot` puts all folders under one share. The submitters may see the folder names `Processing`,
  `Archive` and `Secrets` if the ACL of `DataRoot` itself lets them list it, but cannot open them.
- If you prefer one share per folder (`Inbox` with Change; `Completed`, `Rejected` and `Docs` with Read), the user
  pages' `\\<server>\<share>\Docs` paths no longer match, so tell the submitters the paths yourself.
- Do not share `InstallDir\docs` (the staff site). It is readable by administrators, SYSTEM and the service account
  only. To read it from another machine, open it as an administrator through the administrative share, for example
  `\\<server>\c$\Program Files\MimVnaRetrieval\docs\index.html`.

## Upgrade

The state is in SQL, so an upgrade is a stop, copy, migrate, start.

1. Publish and build the docs as in steps 1 and 2 above.
2. Stop **every** worker using this database. Back up the database. Apply `sql\002_hardening.sql`,
   `sql\003_transfer_recovery.sql` and `sql\004_attempt_ledger.sql` in order, with `sqlcmd -b`. Confirm version 4 in `mvr.SchemaVersion`.
   Migration 003 reserves all existing primary and additional job IDs. Investigate any duplicate across transfers
   before continuing. It also routes queued retries from the old no-match policy back to `UNKNOWN` for review.
   Migration 004 starts the immutable attempt journal; it does not invent historical acknowledgements or sending times.
   Check historical failed transfers for unresolved remote work before restarting. Never mix worker versions
   or roll back to a worker that ignores review holds.
3. Re-run `install-service.ps1` with the same arguments (including `-DocsDir`). It stops the service, replaces the
   program files and both docs folders, re-applies the folder ACLs and the data-folder paths, and keeps your
   `appsettings.json`.
4. Compare the installed `appsettings.json` with the one in the new publish folder. Keys added in the new version
   are absent from your file, so they run with their code defaults (see the [settings table](#settings)); add them
   if you want different values.
5. `Start-Service MimVnaRetrieval`. Jobs that were running continue: transfers already submitted to MIM are polled
   again, and uncertain ones are reconciled.

A graceful stop waits up to `MimApi:HttpTimeoutSeconds` plus 30 seconds for a submission in flight, so a stop does
not normally leave an uncertain transfer. Files removed from a new build are not deleted from the install folder.

## Changing the service account or submitter group

Use this to move from a test account to a gMSA and an AD group, or to replace either one later. The jobs are in SQL
and the token file is encrypted for the machine (DPAPI, LocalMachine), so neither has to be redone.

1. **Create the new accounts** (AD administrators). Create the gMSA and allow the app server's computer account to
   retrieve its password (`PrincipalsAllowedToRetrieveManagedPassword`). Create the submitter group and add the
   submitters. Then, on the server, in an elevated PowerShell with the ActiveDirectory module:

   ```powershell
   Install-ADServiceAccount '<gMSA>'
   Test-ADServiceAccount '<gMSA>'    # must print True
   ```

2. **Grant the gMSA "Log on as a service"** (Local Security Policy, User Rights Assignment). If a GPO manages that
   right on the server, add the gMSA there instead: the GPO overwrites a local grant.
3. **Give the gMSA its SQL access** with the `CREATE LOGIN`, `CREATE USER` and `GRANT` statements from install step 3.
4. **Re-run the install script** from the repository copy outside `DataRoot`, with the same `-InstallDir` and
   `-DataRoot` as before, the new accounts, and the previous service account and submitter group in
   `-RemovePrincipal` (name an account once if it was both):

   ```powershell
   .\deploy\install-service.ps1 -PublishDir .\publish -ServiceAccount '<DOMAIN>\<gMSA>$' `
       -GroupManagedServiceAccount -SubmitterGroup '<DOMAIN>\<submitter group>' -DocsDir .\artifacts\docs `
       -DataRoot '<DataRoot>' -RemovePrincipal '<DOMAIN>\<previous account>', '<DOMAIN>\<previous group>'
   ```

   For an account that was already deleted, give its SID as `icacls` shows it, for example `*S-1-5-21-...`. The script
   stops before changing anything if a name does not resolve, or is the new service account, the new submitter
   group, Administrators or SYSTEM. The docs folders are reset on every run, so the previous accounts lose access
   there too.
5. **Update the share permissions** if the share names the previous group:
   `Grant-SmbShareAccess -Name <share> -AccountName '<DOMAIN>\<submitter group>' -AccessRight Change`, then
   `Revoke-SmbShareAccess -Name <share> -AccountName '<DOMAIN>\<previous group>'`.
6. **Reduce the previous account's other rights.** Remove its "Log on as a service" right. In SQL, if it still runs
   `status` and `cancel`, leave it the operator grants only:

   ```sql
   REVOKE INSERT, UPDATE ON SCHEMA::mvr FROM [<DOMAIN>\<previous account>];
   GRANT UPDATE ON mvr.Job TO [<DOMAIN>\<previous account>];
   GRANT INSERT ON mvr.AuditEvent TO [<DOMAIN>\<previous account>];
   ```

   Otherwise `DROP USER [<DOMAIN>\<previous account>];` in the database and drop its login if nothing else uses it.
7. **Start and check.** `Start-Service MimVnaRetrieval`, then:
   - `(Get-CimInstance Win32_Service -Filter "Name='MimVnaRetrieval'").StartName` shows the gMSA;
   - the Application event log shows the service started, with no SQL login or token errors;
   - `icacls '<DataRoot>\Inbox'` and `icacls '<DataRoot>\Secrets'` no longer list the previous accounts;
   - a member of the new group drops a test `.mimjob` through the share and gets its result in `Completed`. This is
     the check that the gMSA itself can read the token, reach SQL and write the folders; `locations`, `status` and
     `cancel` run as you, not as the service.

## Token rotation

1. In MIM, generate a new Assistant web token (Web Token Generator) with the **assistant** capability.
2. As an administrator on the server run `MimVnaRetrieval.exe protect-token` and paste the token. It is stored
   with DPAPI (LocalMachine scope) at `MimApi:TokenFile`.
3. Nothing else is needed: the service re-reads the file when its last-write time changes, so no restart is required.
   If submissions had paused because of an expired token (`HTTP_401`, `HTTP_403` or `TOKEN_UNAVAILABLE` in the event
   log), they resume within 5 minutes.
4. Check with `MimVnaRetrieval.exe locations`.

The token file can be decrypted only on the machine that wrote it. If you move the service to another server, run
`protect-token` there.

## Command-line commands

`MimVnaRetrieval.exe` runs a command and exits when its first argument is one of the commands below (case is
ignored). Run it with no arguments, or with anything else, and it starts as the service host. Every command first
loads `appsettings.json` from the install folder and checks the `Service` settings. A missing file or an invalid
`Service` value stops any command, even `help`, with an unhandled exception, not exit code 2. `MimApi` settings are
checked only by commands that use them (`protect-token`, `locations`, `validate --resolve`); an invalid value there
gives exit code 2.

| Command | What it does | Needs |
|---|---|---|
| `validate` | `validate <file.mimjob> [--resolve]` checks a file with the same decoder and parser as the service and prints errors, warnings and a summary (requests, patients, VNA retrievals after merging). With `--resolve` it also looks up the source, staging AE, staging list and destination in MIM. Exit 0 when valid, 1 when invalid or no file was given. | Nothing for the file check. `--resolve` needs the token file and MIM. |
| `protect-token` | Prompts for the MIM Assistant token (hidden input) and stores it DPAPI-encrypted at `MimApi:TokenFile`. Exit 0 when saved; exit 1 if fewer than 20 characters were typed (nothing is saved). | The token folder must exist. No SQL, no MIM. |
| `locations` | Lists the MIM search sources and send-to destinations of type DCM or RPL (ignoring the location cache), with their unique IDs. Exit 0. | Token file and MIM. No SQL. |
| `status` | `status [jobId]` shows one job (exit 1 if it does not exist), or with no job ID every job in status `VALIDATED` or `RUNNING`. Each line shows the job ID, name, status, destination and the number of requests per status, then `UNLISTED_COPIES=n` when n copies of the job finished with an unlisted-series warning. A non-numeric argument is ignored. Exit 0. | SQL, with `SELECT` on schema `mvr`. |
| `cancel` | `cancel <jobId>` flags an active job for cancellation and records `DOMAIN\user` of the caller as audit event `CANCEL_REQUESTED`. Exit 0 when flagged; exit 1 if the ID is missing, not a number, or the job is not `VALIDATED` or `RUNNING`. | SQL, with `UPDATE` on `mvr.Job` and `INSERT` on `mvr.AuditEvent`. |
| `help` | Prints usage and exits 0. | A readable `appsettings.json` with valid `Service` settings. |
| `--help` | Same as `help`. | Same as `help`. |
| `-h` | Same as `help`. | Same as `help`. |

Exit codes: 0 success; 1 the command ran and reported a problem; 2 an error caught while the command ran (invalid `MimApi` settings,
unreachable SQL or MIM, unreadable file, missing token folder), with the message on stderr. For example a path to a
file that does not exist makes `validate` exit 2, not 1.

Run `status` and `cancel` as an operator whose Windows account has the SQL rights above; they use integrated
authentication with the connection string in the install folder's `appsettings.json`.

## Status and cancel

```text
status 42
    42  GBM-MRI-Pilot-01               RUNNING                -> Research Data        COMPLETED=3  COPYING=1  PENDING=6
```

For a wider view use the view `mvr.vJobProgress` (no MRNs) described under [monitoring](#monitoring).

### Cancel semantics

`cancel <jobId>` only sets a flag. The engine applies it on its next pass, within `Service:EnginePollSeconds`:

- transfers not yet sent to MIM (status `PENDING`) become `CANCELLED`, open requests (`PENDING` or `COPYING`)
  become `CANCELLED` with a message that starts "Job cancelled." and keeps what the request already said, including
  any unlisted-series warnings, and the job becomes `CANCELLED` at once;
- the MIM Assistant API has no cancel endpoint, so transfers **already submitted keep running**: their images still
  arrive in the staging list and, for copies, in the destination. They are still polled and recorded;
- the result files are written on the next pass and do **not** reflect transfers that finish after the cancel.
  This is a recorded decision (code review M-h): to see what actually landed, check the MIM client or `mvr.Transfer`;
- anyone with the SQL rights can cancel any job. Who did it is recorded as `CANCEL_REQUESTED`, then the engine
  records `JOB_CANCELLED`. Grant those rights to operators only.

A cancelled job can still have uncertain submissions. Their deadlines and review holds remain in force.

## Reviewing uncertain transfers

A failed local transfer may still be running in MIM. A review hold prevents other jobs from submitting overlapping
work. It does not stop independent requests or cancel a remote job.

1. Locate `NeedsReview = 1` rows in the query below. Use the protected job and transfer records to identify the
   intended route, operation, series or search window. Check Assistant logs, in-flight work and destination contents.
   Check the source as well for MOVE. An empty history alone cannot establish that nothing happened.
2. Keep the hold if the result remains unclear. Confirm that no worker or remote operation can still send the
   old request. Check pending overlaps, including work queued since the failure. Cancel redundant jobs and confirm
   cancellation before release. Arrange a separate request for any work still needed only after verification.
3. A designated reviewer with `EXECUTE` on `mvr.ReleaseTransferReview` can release the exact failed claim below.
   Supply the observed transfer ID and claim token (SQL `NULL` only for a legacy null token) and a non-PHI ticket
   reference. Restrict this permission to reviewers. The service does not need it.

   ```sql
   EXEC mvr.ReleaseTransferReview @transferId, @expectedClaim, @reference;
   ```

The procedure records the reviewer login and reference as `REVIEW_RELEASED` atomically with clearing the flag.
It leaves the original transfer failed and the results unchanged. Other eligible queued work can run on the next tick.
A stale token, a repeated release or an audit error leaves the hold unchanged.

An accepted direct reply is also recorded on its original claim before the transfer is updated. If the worker
stopped between those writes, Pass 3 can project the receipt on the same claim and endpoint without another POST.
If the original claim is no longer current, or a late reply arrives after a review release, its independent hold
continues to block the patient's overlapping work. Locate such holds using the following restricted query:

```sql
SELECT a.TransferId, a.ClaimToken, a.ArmedAt, e.EventTime
FROM mvr.TransferAttempt a JOIN mvr.TransferAttemptEvent e ON e.ClaimToken = a.ClaimToken
WHERE e.EventType = 'OBSERVED' AND e.Outcome = 'Accepted'
  AND NOT EXISTS (SELECT 1 FROM mvr.TransferAttemptEvent d
      WHERE d.ClaimToken = a.ClaimToken AND d.EventType IN ('BOUND','REVIEW_RELEASED','LATE_ACK_RELEASED')
        AND d.EventId > e.EventId);
```

A designated reviewer may also be granted `EXECUTE` on `mvr.ReleaseUnprojectedAttempt`. Use it only after
verifying the exact old attempt and confirming no work can still arrive, as in steps 1 and 2 above.
The procedure refuses an in-flight transfer, leaves its status and ordinary review flag unchanged, and
audits the claim and non-PHI reference.

```sql
EXEC mvr.ReleaseUnprojectedAttempt @transferId, @expectedClaim, @reference;
```

The ledger retains the patient scope and MIM job IDs; protect it as clinical data. Absence of a response row
does not prove a POST was never sent. Do not edit or delete ledger rows.

## Monitoring

| Where | What to look at |
|---|---|
| Windows **Application** event log, source `MimVnaRetrieval` | Service start and folder checks, files accepted and rejected, job accepted, transfers accepted, submission pauses, engine lock messages, job completion, and every error. Messages use job IDs, request IDs and MIM job IDs, not MRNs. |
| `mvr.vJobProgress` | One row per job: status, `CancelRequested`, timestamps, `RequestCount` and the number of requests per status (`RequestsPending`, `RequestsCopying`, `RequestsCompleted`, `RequestsNoMatch`, `RequestsReview`, `RequestsFailed`, `RequestsCancelled`). No MRNs. |
| `mvr.Transfer` | One row per call to MIM: kind, status, attempts, MIM job ID, MIM status, submission time and failure reason. |
| `mvr.AuditEvent` | The audit trail. Every event type is listed in [security](security.md#audit-events). |
| `status` | The same counts per request status, from the command line. |

Useful queries:

```sql
SELECT * FROM mvr.vJobProgress ORDER BY JobId DESC;

SELECT TransferId, Kind, Status, Attempts, MimJobId, MimStatus, SubmittedAt, FailureReason
FROM mvr.Transfer WHERE JobId = @JobId ORDER BY TransferId;

SELECT * FROM mvr.AuditEvent WHERE JobId = @JobId ORDER BY EventTime;

-- Transfers waiting on a decision: uncertain submissions and stalls
SELECT TransferId, JobId, Kind, Status, SubmittedAt, ReconcileAt, NeedsReview, ClaimToken, FailureReason
FROM mvr.Transfer WHERE Status = 'UNKNOWN' OR NeedsReview = 1;
```

Event log messages worth alerting on:

| Message (start) | Level | Meaning |
|---|---|---|
| `Another MimVnaRetrieval instance holds the engine lock for this database` | Error | A second instance is idle. See [single instance](#one-engine-per-database). |
| `MIM submissions paused:` | Error | MIM refused the token (`HTTP_401`, `HTTP_403`, `TOKEN_UNAVAILABLE`) or is throttling (`HTTP_429`). Nothing was sent; submissions retry after 5 minutes. |
| `Engine tick failed; retrying next cycle.` and `Intake cycle failed.` | Error | An unexpected error in a pass. The loop carries on. |
| `Ingesting ... failed; rejecting it.` | Error | An unexpected error for one file; the file was rejected with a generic message. |
| `Could not ingest ... (transient, ... consecutive failures)` | Warning | SQL, disk or MIM trouble. Logged on the 1st, 2nd, 4th, 8th ... consecutive failure of the same file. |
| `requires manual review` | Error | Check the [review queue](#reviewing-uncertain-transfers). An overlapping transfer can be blocked. |
| `outcome uncertain ... will reconcile` | Warning | A POST got no clear answer; see [reconciliation](process.md#reconciliation). |
| `Job ... cancelled.` | Warning | A cancel was applied. |
| `Job ...: transfer ... was no longer ... under this claim` | Warning | The result of a POST, of a [reconciliation](process.md#reconciliation) decision or of a [poll](process.md#poll-pass-2) was not written because the transfer changed after the engine claimed or read it: it was settled or claimed again by another writer. The line names what was not recorded: a MIM job ID, a job ID conflict, MIM's rejection with its error code, MIM's `NO_SERIES` answer (for a copy, the retry it would have scheduled or the `FAILED` mark of its last attempt), the return to `PENDING` after a submission that was not sent (with its error code), the recovery or review decision, or the `FINISHED` or `FAILED` mark a poll would have written, with its cause (for example a MIM job that failed, or one past the stall limit). The transfer row was not changed, and no audit event was written for it; the transfer stays as the other writer left it. A refused `FINISHED` mark of a retrieval also stores none of the series MIM listed, as the line says. If it repeats, look for a second instance or manual changes to `mvr.Transfer`. |
| `Job ... request ... was no longer PENDING` or `... was no longer COPYING` | Warning | A request's status change in [selection](process.md#selection) (pass 5) or [close-out](process.md#close-out) (pass 7) was not written because the request changed after the pass read it, for example a cancellation set it to `CANCELLED`. The line names what was not recorded: the `FAILED` or `CANCELLED` mark after a failed or cancelled retrieval, the selection with its outcome status (no decisions were stored and no copy was queued), or the `COMPLETED` or `FAILED` mark of a request whose copies have ended. The request stays as the other writer left it. If it repeats, look for a second instance or manual changes to `mvr.Request`. |
| `Job ... was no longer active` | Warning | A close or a cancellation was not written because the job changed after the pass read it: a cancel request arrived (it is applied on the next pass), or something else had already ended the job. Nothing was changed. If it repeats, look for a second instance or manual changes to `mvr.Job`. |

### One engine per database

The service takes a SQL Server application lock (`MimVnaRetrieval.Engine`) when it starts. A second instance pointed
at the same database stays running but idle and logs `Another MimVnaRetrieval instance holds the engine lock for
this database`. It takes over within one poll if the first instance stops. The lock is checked again before every
submission to MIM. See [architecture](architecture.md#single-instance-lock).

## TLS

The service uses normal Windows certificate validation. If the MIM server's certificate is not trusted by the server
(self-signed or internal CA), the preferred fix is to install the issuing CA in the machine's Trusted Root store.
As a fallback, set `MimApi:TrustedCertificateThumbprint` to the certificate's SHA-256 fingerprint (64 hex digits; a
40-digit SHA-1 thumbprint is still accepted). Spaces and colons are ignored. The pin is used only when normal
validation fails, and then only that certificate is accepted. Validation is never switched off entirely. See
[security](security.md#tls-and-certificate-pinning) for what a pin does and does not check.

The host name in `MimApi:BaseUrl` must be one of the names on MIM's certificate. MIM's own generated certificate
lists the server's fully qualified name (and `localhost` and IP addresses), not its short name, so use the fully
qualified name. A short name fails with "The SSL connection could not be established" even when the CA is trusted.
To see the names, the issuer and the SHA-256 fingerprint, open `https://<mim-host>:17443/` in a browser on the server
and view the certificate.

SQL Server works the same way. The connection string has `Encrypt=true;TrustServerCertificate=false`, so the name
in `Server=` must be on the SQL Server certificate, usually the fully qualified name. If the certificate carries a
different name (for example a cluster or alias name), either use that name in `Server=` or add
`HostNameInCertificate=<name on the certificate>;`. Do not set `TrustServerCertificate=true`: it turns off the
certificate check on a connection that carries PHI.

## Troubleshooting

Submitter-visible errors (rejection messages, review reasons) are explained in the [FAQ](faq.md). These are the
operator-side symptoms.

| Symptom | Check |
|---|---|
| File stays in Inbox | It is still being written or is locked, or the service account lacks Modify on `Inbox`. Files must be unchanged for `Service:FileStableSeconds` across two scans. |
| File stays in Processing, no job appears | MIM API unreachable, token problem, or SQL unreachable. Check the event log and run `locations`. Other files are still processed. |
| Rejected with "Internal error while processing this file" | An unexpected error for that file. The event log has the details (`Ingesting ... failed; rejecting it.`). |
| Rejected: "not valid UTF-8" or "UTF-16" | The submitter must save the file as UTF-8 (Notepad: Save As, Encoding UTF-8). |
| Service stops right after starting, a setting is named as invalid | Fix that value in `appsettings.json` (see the [settings table](#settings)). |
| Service stops right after starting: "Data folder(s) missing" | Run `install-service.ps1` (it creates the folders with restricted permissions), or fix the `Service:*Path` settings. |
| `install-service.ps1`: "... is -DataRoot (...) or inside it" | Copy the repository (with `publish` and `artifacts\docs`) to a folder outside `-DataRoot`, and run the script from there. |
| Service runs but does nothing: "Another MimVnaRetrieval instance holds the engine lock" | Another server or a second copy of the service uses the same database. Stop one of them. |
| "MIM submissions paused: HTTP_401" or "HTTP_403" or "TOKEN_UNAVAILABLE" | Token expired, revoked, missing the assistant capability, or unreadable. Rerun `protect-token`. Submissions resume within 5 minutes. |
| "MIM submissions paused: HTTP_429" | MIM is throttling. The service retries after 5 minutes. Lower `Service:MaxConcurrentRetrievals` or `Service:MaxConcurrentCopies` if it keeps happening. |
| Every transfer `FAILED` with "incompatible" | Step 1 destination is not a DICOM receiver. Check `Service:DefaultStagingAe`. |
| Retrieval `NO_SERIES` but images exist | MRN format in the VNA (leading zeros or issuer), modality code, or dates outside the window. |
| Request message or copy warning `MIM job history lists n of m series; verify the unlisted series at the destination` | MIM finished the copy but did not list every series. Search the destination in the MIM client for the request's series, and resubmit by hand only the ones that are missing (see [several series in one copy request](known-limitations.md#verify-or-group)). The job closes `COMPLETED_WITH_ISSUES` and its audit detail ends with `UNLISTED_COPIES=n`. |
| Request message `k copies list fewer series than requested (unlisted: n MR, ...); see COPY_SERIES_UNLISTED in the audit trail.` | The request's per-copy warnings passed 1000 characters and were replaced by this one sentence; k is the number of copies that warned about this request's own series ("1 copy lists ..." when k is 1) and the list totals their unlisted series by modality. If the list is too long, its least frequent modalities are merged into one `n other modalities` entry; after that, later totals for a single modality are approximate, while k and the sum of the counts stay exact. The per-copy detail is in the `COPY_SERIES_UNLISTED` audit events. Check the request's series at the destination as for the single warning above. |
| Copy `FAILED: ... lists none of the m series requested` | The series are not yet in the staging list, or MIM matched nothing. Check the staging list in the MIM client. |
| Copy `FAILED: matched only n of m series` | Only for a copy with no stored series (`mvr.RequestSeries`), which is compared by count. Check the destination in the MIM client before resubmitting. |
| Transfer `FAILED: Submission outcome unknown.` | Check [review holds](#reviewing-uncertain-transfers). No automatic retry follows an uncertain submission. |
| Transfer `FAILED` with a MIM job ID conflict | MIM returned a job ID already attached to another transfer (audit event `MIM_JOB_ID_CONFLICT`). Check both transfers in MIM. |
| Transfer `FAILED: Still <MIM status> after n min` (for example `Still RUNNING after 245 min`) | The stall limit passed (audit event `TRANSFER_STALLED`). The MIM job may still be running; verify in MIM before resubmitting. |
| Transfer `FAILED: MIM job history not found.` | MIM no longer knows the job ID and the stall limit passed. Check in MIM. |
| A finished job has no result files | Results are retried on every pass. Look for `Writing results for job ... (will retry)` in the event log: usually a permission problem on `Completed` or `Archive`. |
| `locations` (or any MIM call): "The SSL connection could not be established" | MIM's certificate is not trusted, or the host in `MimApi:BaseUrl` is not a name on it. Use the fully qualified name, then trust the CA or set the pin (see [TLS](#tls)). |
| `status`, `cancel` or the service: "The target principal name is incorrect" | The name in `Server=` is not on the SQL Server certificate. Use the fully qualified name, or add `HostNameInCertificate=` (see [TLS](#tls)). |
| `status` or `cancel` exits with code 2 | Invalid `MimApi` settings, or SQL unreachable or missing rights for your account. The message is on stderr. (Invalid `Service` settings end in an unhandled exception instead.) |
| `validate --resolve` says no location is named ... | The name is not in MIM's list for that role. Run `locations` and compare. |
| Submitters cannot open the docs | The share exists, the submitter group has share permission, and `DataRoot\Docs` was deployed (`-DocsDir`). Open `index.html` from the UNC path. |

## Settings

Settings are read from `appsettings.json` in the install folder. Environment variables override them, using a double
underscore for the section separator: `Service__FilePollSeconds` or `MimApi__BaseUrl`. They are checked when the
service (or any command) starts; an invalid value stops it with a message naming the setting, in the event log or on
the console.

The **code default** is the value used when a key is absent from `appsettings.json`. The **appsettings.json** column
is what the shipped file contains. A key you did not add after an upgrade runs with its code default.

### Service

| Setting | Code default | appsettings.json | Unit | Meaning and validation |
|---|---|---|---|---|
| `Service:InboxPath` | `D:\MimVnaRetrieval\Inbox` | same | path | Where submitters drop job files. Written by the install script. Must be set, differ from the other four data folders, and exist (the service never creates it). |
| `Service:ProcessingPath` | `D:\MimVnaRetrieval\Processing` | same | path | Where an accepted file is moved (renamed with a `yyyyMMdd-HHmmss_` prefix) while it is ingested and its job runs. Same rules as the Inbox path. |
| `Service:CompletedPath` | `D:\MimVnaRetrieval\Completed` | same | path | Where result CSVs are written. Readable by the submitter group. Same rules as the Inbox path. |
| `Service:RejectedPath` | `D:\MimVnaRetrieval\Rejected` | same | path | Where the `.errors.txt` report of a rejected file is written. Same rules as the Inbox path. |
| `Service:ArchivePath` | `D:\MimVnaRetrieval\Archive` | same | path | Service-only folder for original job files (they contain MRNs) after rejection or once results are written. Same rules as the Inbox path. |
| `Service:JobFileExtension` | `.mimjob` | same | text | Extension of the files picked up, including the dot. Non-blank and must start with `.`. |
| `Service:FilePollSeconds` | 15 | 15 | seconds | Time between scans of the Inbox and Processing folders. At least 1. |
| `Service:FileStableSeconds` | 10 | 10 | seconds | A file must keep the same size and write time for this long before it is moved to Processing. At least 0. In practice the wait rounds up to the next scan, so it is never shorter than `Service:FilePollSeconds`. |
| `Service:EnginePollSeconds` | 30 | 30 | seconds | Time between engine passes that submit, poll and close transfers. At least 1. |
| `Service:MaxConcurrentRetrievals` | 1 | 1 | count | Global limit, across all jobs, on VNA retrievals active in MIM at once. Also the ceiling for a job's own `--max-concurrent` (a larger value is lowered with a warning). Raise only with the VNA and PACS team's agreement. At least 1. |
| `Service:MaxConcurrentCopies` | 2 | 2 | count | Global limit on staging-to-destination copies active in MIM at once (about 15 seconds each in testing). At least 1. |
| `Service:MaxWindowDays` | 90 | 90 | days | Largest `--window-days` a job may use; a larger value rejects the job. 0 to 3650. |
| `Service:MaxMergedWindowDays` | 120 | 120 | days | Longest span, first start to last end, into which overlapping windows of one patient and modality are merged. A single window longer than this is still retrieved on its own, not rejected. At least 1. |
| `Service:MaxRowsPerJob` | 2000 | 2000 | rows | Most request rows in a job file; a larger file is rejected. At least 1. |
| `Service:MaxSeriesPerCopyRequest` | 5 | 5 | series | Series in each staging-to-destination copy request. 1 sends one exact UID per request; above 1 sends an OR group of UIDs. 5 was verified against MIM in the pilot; a higher value is not. See [several series in one copy request](known-limitations.md#verify-or-group). At least 1. |
| `Service:ExclusiveApiSubmitter` | `false` | `false` | boolean | Permit recovery of exact COPY requests by history. Enable only after [exclusive endpoint qualification](known-limitations.md#verify-reconciliation). This setting grants no access controls. |
| `Service:MaxSubmitAttempts` | 3 | 3 | count | Maximum attempts for a copy explicitly answered `NO_SERIES`. At least 1. |
| `Service:ReconcileGraceMinutes` | 10 | 10 | minutes | Fixed delay from claim to the [recovery decision](process.md#reconciliation). At least 1. Keep it longer than the HTTP timeout. |
| `Service:CopyNoSeriesRetryMinutes` | 5 | 5 | minutes | Delay before a copy that MIM answered with "no series found" is tried again (Clinical may still be indexing). At least 1. |
| `Service:RetrievalStallMinutes` | 240 | 240 | minutes | A retrieval still not finished in MIM this long after submission is marked `FAILED` for manual review (the MIM job is not cancelled). At least 1. |
| `Service:CopyStallMinutes` | 60 | 60 | minutes | The same limit for copy transfers. At least 1. |
| `Service:DefaultSource` | `OSU_RAD` | `OSU_RAD` | MIM name | Search source used when a job has no `--source`. No check of its own; the resulting job is checked against `Service:AllowedSources`. |
| `Service:DefaultStagingAe` | a built-in MIM unique ID (the MIM-RECEIVER receiver) | same | MIM unique ID | Send-to destination (the staging AE) used when a job has no `--staging-ae`. Checked against `Service:AllowedStagingAes` for each job, not at startup. |
| `Service:DefaultStagingList` | `Clinical` | `Clinical` | MIM name | Staging patient list used when a job has no `--staging-list`. Checked against `Service:AllowedStagingLists` for each job. |
| `Service:AllowedSources` | empty | `["OSU_RAD"]` | list of names or IDs | Search sources a job's `--source` may use (case ignored). Needs at least one non-blank entry, or the service refuses to start. |
| `Service:AllowedStagingAes` | empty | `[<the default staging AE ID>]` | list of names or IDs | Allowed `--staging-ae` values. At least one non-blank entry. |
| `Service:AllowedStagingLists` | empty | `["Clinical"]` | list of names or IDs | Allowed `--staging-list` values. At least one non-blank entry. |
| `Service:AllowedDestinations` | empty | `["Research", "Research Data", "Temp Patient List"]` | list of names or IDs | Allowed `--destination` values. At least one non-blank entry. Production allow-lists may differ from the shipped file. |
| `Service:AllowMoveFromStaging` | false | false | on/off | Permits `--final-op=MOVE`, which deletes the series from the staging list after copying. Even when true, MOVE from a list in `Service:ClinicalStagingLists` is refused. |
| `Service:ClinicalStagingLists` | `["Clinical"]` | `["Clinical"]` | list of names | Staging lists that also serve clinical care. MOVE from these is always refused, because it could delete series that existed before the retrieval. Case ignored. No validation. |

### MimApi

| Setting | Code default | appsettings.json | Unit | Meaning and validation |
|---|---|---|---|---|
| `MimApi:BaseUrl` | `https://<mim-host>:17443/mim/api/v1/assistant/` | same | URL | Base address of the MIM Assistant API. A trailing `/` is added if missing. Must be an absolute https URL. The code and the shipped file name the production MIM host by its fully qualified name, so check it on every deployment. The host must be a name on MIM's certificate (see [TLS](#tls)). |
| `MimApi:TokenFile` | `D:\MimVnaRetrieval\Secrets\mim-assistant-token.bin` | same | path | The DPAPI-protected token file written by `protect-token`. Written into `appsettings.json` by the install script. Must be non-blank; the folder must exist when the token is saved. |
| `MimApi:RequestTimeoutSeconds` | 180 | 180 | seconds | Sent to MIM as the `Request-Timeout` header. MIM reads it as seconds. At least 1. |
| `MimApi:HttpTimeoutSeconds` | 240 | 240 | seconds | Client-side limit. Must be strictly greater than `MimApi:RequestTimeoutSeconds`, or the client gives up before MIM answers and slow transfers become uncertain. The service also waits this long plus 30 seconds on shutdown for a submission in flight. |
| `MimApi:TrustedCertificateThumbprint` | none (null) | `""` (none) | hex thumbprint | Optional pin for the MIM server certificate, used only when normal validation fails. Blank, or 64 hex digits (SHA-256, preferred) or 40 (SHA-1); spaces and colons ignored. |
| `MimApi:LocationCacheMinutes` | 30 | 30 | minutes | Intended cache lifetime of the MIM location lists. At least 0. **Currently has no effect:** intake and the `locations` command always reload the lists (see [known behaviour](known-limitations.md#known-behaviour)). |

### Other settings

These are not options classes, so they have no code default; the shipped file holds the values.

| Setting | appsettings.json | Meaning |
|---|---|---|
| `ConnectionStrings:MimVna` | `Server=<sql-host>;Database=MimVnaRetrieval;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;Application Name=MimVnaRetrieval` | SQL Server connection string. Required: the service and the `status` and `cancel` commands fail without it. The single-instance lock connection forces pooling off. The shipped file names the production SQL Server by its fully qualified name, so check it on every deployment. `Server=` must be a name on the SQL Server certificate (see [TLS](#tls)). |
| `Logging:LogLevel` | `Default` Information, `Microsoft.Hosting.Lifetime` Information, `System.Net.Http.HttpClient` Warning | Standard .NET logging levels. |
| `Logging:EventLog` | `SourceName` `MimVnaRetrieval`, level Information | The Windows event log source and minimum level. |

## Where things are

| What | Where |
|---|---|
| Program and `appsettings.json` | `C:\Program Files\MimVnaRetrieval` (the install folder) |
| Staff documentation (this site) | `<install folder>\docs` |
| Data folders | `Inbox`, `Processing`, `Completed`, `Rejected`, `Archive`, `Secrets` under the data root |
| User documentation | `DataRoot\Docs` |
| Token file | `Secrets\mim-assistant-token.bin` |
| Log | Windows Application event log, source `MimVnaRetrieval` |
| Vendor MIM Assistant API specification | [MIM Assistant API (vendor specification)](../api/assistant.html) |
| API reference for this service's code | [API reference](api/index.html) |
