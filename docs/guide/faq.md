# FAQ and common errors

This page lists every message the service can give when it rejects a file, says what it means, and tells you how
to fix it. It also explains why a request needs review and how long a job takes.

## How to read a rejection report

When a file fails a check, the service writes a text file ending in `.errors.txt` into the **Rejected** folder
(`\\<server>\<share>\Rejected`). The file name starts with the date and time the service picked your file up.
The report lists every problem found **at that stage**, one per line. Row problems are checked only after the
directives and header are correct, and locations only after the rest of the file passes, so after a fix you
may get a second report.

Most lines start with `Line 14:`. That is the line number in your file, counting every line including comments and
blank lines. A row error can list several problems on one line, separated by `;`.

The tables below show each message without the `Line n:` prefix and without the values that change from file to
file (names, numbers, lists). Those are shown as `...`. The text in backticks is the part that stays the same.

Rejected files are removed from the Inbox. Fix **your own copy** and submit it again.

## File could not be read

| Message | What it means | Fix |
|---|---|---|
| `The file is larger than` ... `MB.` | The file is over the size limit (10 MB). | Split the job into several smaller files. Check that you did not paste something large into it. |
| `The file is saved as UTF-16 (Unicode). Save it as 'CSV UTF-8' or UTF-8 text and submit it again.` | The file's text encoding is UTF-16, which Notepad calls "Unicode". | In Notepad, choose File > Save As > Encoding > UTF-8. In Excel, pick **CSV UTF-8**. |
| `The file is not valid UTF-8 (it looks like ANSI/Windows-1252). Save it as 'CSV UTF-8' or UTF-8 text and submit it again.` | The file is plain "ANSI" text, usually from Excel's ordinary "CSV" option, with accented or special characters. | Save it again as UTF-8, as above. |

## Format line and file structure

| Message | What it means | Fix |
|---|---|---|
| `the first non-blank line must be '#!MIMJOB v1'.` | The first line of text is not the format line. | Put `#!MIMJOB v1` first, exactly. A leading comment line is not allowed. |
| `File is empty or missing the '#!MIMJOB v1' line.` | The file has no text, or no format line. | Add the format line at the top. |
| `No data section found. Add a CSV header line after the #MIM directives.` | There is no header row with column names. | Add the header line: `request_id,mrn,reference_date,...`. |
| `The data section contains no valid rows.` | There is a header, but no usable requests. | Add at least one row. With `--on-row-error=skip`, this also appears when every row was bad. |
| `The job has` ... `rows; the limit is` ... `Split it into smaller jobs.` | Too many rows in one file. The message gives the limit. | Split the file. |

## Directive errors

| Message | What it means | Fix |
|---|---|---|
| `#MIM directives must appear before the CSV header.` | A `#MIM` line sits below the header row. | Move every directive above the header line. |
| `looks like a directive but is not written '#MIM --key=value' (one space after #MIM).` | A line looks like a directive but is mistyped, such as `#MIM--window-days=30` or `# MIM --selection=...`. | Write it as `#MIM --name=value`, with exactly one space after `#MIM`. If you meant a comment, do not start it with `# MIM --`. |
| `directives must look like '#MIM --key=value'.` | A `#MIM` line has no `--name`. | Add the two dashes: `#MIM --window-days=30`. |
| `unknown directive` ... | The name after `--` is not a directive the service knows. | Check the spelling against the [directive table](submitter-guide.md#directives). |
| `appears more than once` | The same directive is given twice. | Keep one line for each directive. |
| `Missing required directive` ... | One of the four required directives is missing or empty. | Add `--job-name`, `--owner`, `--destination` and `--modalities`. |
| `--job-name may contain only letters, digits, '.', '_' and '-' (max 64).` | The job name has a space or another character that is not allowed, or is too long. | Use letters, digits, `.`, `_` and `-` only, up to 64 characters. |
| `--owner is longer than 128 characters.` | Owner text is too long. | Shorten it. |
| `--description is longer than 512 characters.` | Description is too long. | Shorten it. |
| `--protocol is longer than 64 characters.` | Protocol text is too long. | Shorten it. |
| `is not on this server's allow-list` | A location directive names a list or location that you may not use. The message lists the allowed values. | Use one of the allowed values. Ask your administrator if you need a new one. |
| `no allowed values are configured on this server` | The server has no allowed values for that setting. | This is a server setup problem. Tell your administrator. |
| `--destination must be different from the staging list.` | The destination is the same list that the images are first retrieved into. | Choose a different destination list. |
| `--final-op must be COPY or MOVE.` | An unknown value for `--final-op`. | Use `COPY`, or leave the directive out. |
| `--final-op=MOVE is disabled on this server (it deletes the series from the staging list).` | `MOVE` is switched off. | Use `COPY`, or leave the directive out. |
| `--final-op=MOVE is never allowed from the clinical list` ... | `MOVE` would delete from the clinical patient list, which is never allowed. | Use `COPY`. |
| `--window-days must be a whole number from 0 to` ... | The window is not a whole number, is negative, or is above the server limit. | Use a whole number from 0 up to the limit in the message. |
| `--modalities:` ... `is not a DICOM modality code.` | A modality is not 2 to 8 letters, such as `MR` or `CT`. | Use DICOM codes only, separated by `;` or `,`. |
| `--exclude-series:` ... `is longer than 64 characters.` | One exclude term is too long. | Shorten the term. |
| `--selection must be one of` ... | An unknown selection rule. | Use `ALL_MATCHES`, `CLOSEST_STUDY` or `REVIEW_IF_MULTIPLE`. |
| `--on-row-error must be 'reject' or 'skip'.` | An unknown value. | Use `reject` or `skip`. |
| `--max-concurrent must be a whole number of at least 1.` | Not a whole number, or less than 1. | Use 1 or more, or leave the directive out. |

## Location errors

After the file passes its own checks, the service looks up your destination, and the other locations, in MIM.
These messages begin with the directive name, for example `--destination (send-to destinations):`.

| Message | What it means | Fix |
|---|---|---|
| `location named` ... `is available to MIM Assistant.` | MIM does not have a location with that name. | Check the spelling. Ask your administrator for the exact destination list name. |
| `locations (` ... `use the uniqueId instead.` | More than one location in MIM has that name. The message lists their IDs. | Ask your administrator which one you want, and write its ID instead of the name. The administrator must also add that ID to the server's allow-list. |

## Column and row errors

| Message | What it means | Fix |
|---|---|---|
| `duplicate column(s):` ... | A column name appears twice in the header. | Remove the extra column. |
| `required column` ... `is missing.` | The header has no `request_id`, `mrn` or `reference_date` column. | Add it, spelled exactly. |
| `unknown column` ... `Allowed:` ... | The header has a column that is not in the [column table](submitter-guide.md#data-columns). | Remove or rename it. |
| `expected` ... `fields, found` ... | A row has more or fewer values than the header. Usually a comma inside a comment. | Put quotes around text that has a comma, or remove the comma. |
| `unterminated quoted field (values may not span lines)` | A value opens with a quote but never closes it, or has a line break inside. | Close the quote. Keep each row on one line. |
| `request_id` ... `must be 1-64 letters, digits, '.', '_' or '-'` | The request ID is blank, has a space, or is too long. | Use letters, digits, `.`, `_` and `-` only. |
| `request_id` ... `is duplicated` | Two rows share a request ID. Letter case is ignored. | Give every row its own request ID. |
| `mrn must be 1-32 letters/digits (check for spreadsheet formatting such as 9.07953E+08)` | The MRN is blank, has other characters, or Excel turned it into scientific notation. | Retype the MRN as text. See the [spreadsheet warning](submitter-guide.md#spreadsheet-warning). |
| `reference_date` ... `must be yyyy-MM-dd` | The date is not written as year-month-day, for example `2025-03-12`. | Retype it. Excel often saves dates as `3/12/2025`. |
| `reference_date is in the future` | The reference date is after today. | Check the date. |
| `is before 1900-01-01; check for a typo` | The date is very old, such as `0225` for `2025`. | Fix the typo. |
| `study_description_contains is longer than 128 characters` | The filter text is too long. | Shorten it. |
| `comment is longer than 256 characters` | The comment is too long. | Shorten it. |

## Warnings

A warning does not reject a file by itself. It appears in the report, with `Warning:` in front, when the
file is rejected for another reason.

| Message | What it means | Fix |
|---|---|---|
| `Skipped` ... | With `--on-row-error=skip`, a bad row was left out. The rest of the message is the row error. You see it only if the file is rejected for another reason. Otherwise your administrator can find it in the audit log. | Fix the row and submit it in a new file if you still need it. |
| `contains '#'. Inline comments are not supported; the text is used as part of the term.` | An exclude term contains `#`, so a comment on the directive line became part of the term. | Move the comment to its own line. |
| `exceeds the server limit;` ... `will be used.` | `--max-concurrent` is higher than the server allows, so the server limit is used. | None needed. Lower the value if you want to silence the warning. |

## Errors from the service itself

| Message | What it means | Fix |
|---|---|---|
| `Internal error while processing this file` | The service hit a problem it did not expect with your file. The details are in its own log. | Contact your administrator and give them the file name. Do not just resubmit. |
| `An identical file was already submitted as job` ... `Change the file (e.g. --job-name) to run it again.` | You already submitted a file with exactly the same contents, and it was accepted as a job. | If you want a second run, change the file, for example the `--job-name`. If not, look in **Completed** for its results. |

The message for a file over the size limit can also appear here. It is the same message as in the first table.

If nothing seems to happen after you drop a file, wait a minute or two. See
[how long a job takes](#how-long-a-job-takes).

## Why a request needs review

A request is marked `REVIEW_REQUIRED` when the service decides it should not choose for you. Nothing is copied
for that request, so you do not get the wrong study by accident. There are three causes. The `message` column of
`requests.csv` says which one, and `series.csv` shows the reason against each series.

| Message | Cause | What to do |
|---|---|---|
| `studies in the window; choose one and resubmit with study_description_contains or --selection=CLOSEST_STUDY.` | You used `REVIEW_IF_MULTIPLE` (the default) and the window holds more than one study. | Resubmit that row with `study_description_contains` text that picks one study, or use `--selection=CLOSEST_STUDY` or `ALL_MATCHES`. The reason on each series is `REVIEW_MULTIPLE_STUDIES`. |
| `MIM returned series with a missing Patient ID or one that differs from the requested MRN; nothing was copied.` | At least one series has no Patient ID, or a Patient ID that does not match your MRN. The service will not risk copying another patient's images. | Usually the archive or MIM holds this patient under a different or merged ID. Ask your administrator to look at the series. (A lost leading zero more often gives `NO_MATCH`, or another patient's images if the shortened MRN exists, so check MRNs before you submit.) The reasons are `MISSING_PATIENT_ID`, `PATIENT_ID_MISMATCH` and `HELD_PATIENT_ID_MISMATCH`. |
| `MIM returned series without a Study Instance UID, so studies can't be told apart; nothing was copied. Check the series in MIM.` | A series has no Study Instance UID, so the service cannot group series into studies. | Ask your administrator to check the series in MIM. The reason is `REVIEW_NO_STUDY_UID`. |

A job with any request needing review finishes as `COMPLETED_WITH_ISSUES`. (So does a job with a `FAILED` request,
or one where a copy finished with the warning that MIM's job history lists fewer series than were requested.) The
other requests in the job are not held up.

## No studies were found

A request ends as `NO_MATCH` with the message `No eligible series in the window after filters.` The cause is one
of these:

- Nothing in the archive for that MRN, modality and window. Try a larger `--window-days`.
- The MRN does not match how the archive stores it. Check leading zeros.
- Your `study_description_contains` text, or `--exclude-series` terms, removed everything. Check the reason on
  each series in `series.csv`. The reasons `STUDY_DESCRIPTION_FILTER` and `EXCLUDED_SERIES_DESCRIPTION` show that.
- The modality code is wrong. CT is `CT`, MR is `MR`.

## A request failed

A request ends as `FAILED` when a retrieval or a copy failed. The `message` column has the cause. Typical
messages:

| Message | Meaning | What to do |
|---|---|---|
| `VNA retrieval failed:` | The archive retrieval did not work. The text after the colon is the reason. | Ask your administrator. |
| `copy transfers failed:` | One or more copies to your destination failed. | Ask your administrator. Series that did copy are listed with `FINISHED` in `copy_status`. |
| `Submission outcome unknown.` | The service could not tell whether MIM accepted the work. The images may still arrive. | Ask your administrator to verify the outcome. Do not submit the request again while it is under review. |
| `The MIM job may still be running; verify in MIM before resubmitting.` | A step ran longer than the time limit. | Ask your administrator to check MIM. The images may still arrive. |
| `Selected series were not found in the staging list.` | The copy step could not find the series that was just retrieved. | Ask your administrator. |
| `Retrieval cancelled.` | The job was cancelled. | Check with your administrator before resubmitting. |

Give your administrator the job file name, the `request_id` and the `message`.

## How long a job takes

The times below use the service's default settings. Staff can change them.

| Step | Typical time | Why |
|---|---|---|
| Picked up from the Inbox | About 15 to 30 seconds | The service looks in the Inbox every 15 seconds and takes a file once it has stopped changing for 10 seconds. |
| Checked and accepted, or rejected | Within the same minute | The check is quick. It needs MIM to answer to look up the locations. If MIM is not reachable, the file waits and is tried again. |
| Retrieval from the archive | Several minutes for each retrieval | In one test, a window with 33 brain MRI series took about 8 and a half minutes. By default only one retrieval runs at a time across all jobs, so your job waits behind others. |
| Selection and copying | Minutes after retrieval ends | The service checks for progress every 30 seconds. Copies run up to two at a time, one series per copy. |
| Result files written | Within about 30 seconds of the last request ending | The same 30-second check that closes the job writes the files. |

A job with one or two patients can be done in well under an hour if the queue is empty. A job with many patients
can take many hours, because each patient and modality is a separate retrieval and they run one after another.
Plan for a day or more for a large job. Overlapping dates for the same
patient are merged to save time.

A step that runs for more than 4 hours (retrieval) or 1 hour (copying) is marked as failed so that a person can
check it. If MIM is busy or the service's access to MIM has a problem, the service pauses new work for 5 minutes
and tries again.

## Other questions

**My file vanished from the Inbox. Did it work?** Yes, that is normal. You cannot list the Inbox. Look in
**Rejected** for an error report, and **Completed** for results.

**Can I resubmit a rejected file?** Fix the problems in the report first. A rejected file is rejected again if it
is unchanged.

**Can I stop a job?** Ask your administrator. Work that has not been sent to MIM is stopped. Work already sent
keeps running, so some images can still arrive.

**Where are the images?** In the destination list you named. See [reading the results](results.md#where-the-images-are).

**Can I put MRNs in the `comment` column?** Please do not. The comment is for you, and a job file is already a list
of patients.

**Which MRN format do I use?** The same text you would type into MIM or the archive. Keep leading zeros.
