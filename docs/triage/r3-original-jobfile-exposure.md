# R3: Original job files (with MRNs) are readable by the whole submitter group

## Problem
**Actual:** `ResultWriter` moved the original `.mimjob` into `Completed`, and intake rejection moved it into
`Rejected`. The install script grants the submitter group read access on both folders, so any submitter could read
every other submitter's MRN list. The result CSVs deliberately leave MRNs out, but the original undid that.
**Expected:** originals never sit in a folder the submitter group can read.

## Root cause (confidence HIGH)
There was no service-only destination for originals; the code reused the submitter-facing folders. Pass 1 found
the rejection path leaks the same way, which goes beyond the original finding.

## Evidence (Pass 1)
- Lifecycle: Inbox (submitters can write, not read) -> Processing (service only) -> Completed or Rejected (both
  readable by the submitter group). Nothing deletes the file.
- The `.errors.txt` messages do not echo MRN values (the MRN error text is generic), so the reports can stay in
  `Rejected`.
- Red feedback loop: after `ResultWriter.WriteAsync` (LocalDB plus temp folders), `Completed` contained the `.mimjob`.

## Fix
- New `Service:ArchivePath` option (default `D:\MimVnaRetrieval\Archive`) and `ServiceOptions.DataFolders`.
- New `JobFileArchive.Move`, which never overwrites: a name collision gets a GUID suffix. This also fixes the old
  fallback name, which could itself collide.
- `ResultWriter` archives the original as `{jobId:D6}_{name}` and records the new path in the database.
- `IntakeWorker.RejectFile` archives the original as `rejected_{name}` and writes only `{name}.errors.txt` to
  `Rejected`, telling the submitter to fix their own copy.
- `install-service.ps1` creates and locks down `Archive` with no submitter grant, and warns about originals that
  earlier versions left in `Completed`/`Rejected`.
- README updated (sections 1, 2, 4, 5 and 8).

## Tests (`tests/MimVnaRetrieval.Tests/OriginalJobFileExposureTests.cs`)
- `Writing_results_does_not_put_the_original_job_file_in_Completed`: red before the fix, green after. It also
  checks that the original is in Archive and the database path matches.
- `Rejecting_a_file_leaves_only_the_errors_report_in_Rejected` (new seam; written against the new API)
- `Archiving_never_overwrites_an_existing_file`

## Follow-up for existing installs
The install script lists any `*.mimjob` left in `Completed`/`Rejected` and prints the `Move-Item` command. It does
not move them itself, so an administrator decides.
