# Writing a job file

A job file is a plain text file with the extension `.mimjob`. It has three parts: a format line, a block of
settings called **directives**, and a table of **requests**, one per row. This page lists every directive and
column, the limits, and how to submit the file.

## The shape of a job file

```text
#!MIMJOB v1
#MIM --job-name=GBM-MRI-Pilot-01
#MIM --owner=your-username
#MIM --destination=Research Data
#MIM --modalities=MR
#MIM --window-days=15
#MIM --selection=CLOSEST_STUDY
#MIM --exclude-series=localizer;Screen Save
request_id,mrn,reference_date,study_description_contains,comment
P01-01,SYNTH0001,2022-01-18,BRAIN,baseline
```

The rules:

- The first non-blank line must be `#!MIMJOB v1`.
- Directive lines start with `#MIM`, then one space, then `--name=value`. You may also write `--name value`.
  `#MIM` is not case-sensitive. A value may be wrapped in double quotes.
- Each directive may appear once. A directive the service does not know is an error, so typos are caught.
- All directives go **before** the table header line.
- A line that looks like a mistyped directive (`#MIM--window-days=30` or `# MIM --selection=...`) is an error,
  not a comment. Any other line that starts with `#` is a comment and is ignored.
- Do not put a comment at the end of a directive line. Put it on a line of its own.
- The table starts with a header line of column names, then one row per request. Rows that hold only commas are
  ignored (Excel adds these). So are the extra commas Excel adds to the end of lines when it saves.
- Save the file as **UTF-8** and keep it under 10 MB. UTF-16 ("Unicode" in Notepad) and ANSI files are rejected
  with a message that tells you to save as UTF-8.

## Directives

Four directives are required. The rest have defaults.

| Directive | Required | Default | Format and limits |
|---|:-:|---|---|
| `--job-name` | Yes | none | Letters, digits, `.`, `_` and `-`. Up to 64 characters. Used in the result file names. |
| `--owner` | Yes | none | The person responsible, for example your user name. Up to 128 characters. Recorded in the audit trail. |
| `--destination` | Yes | none | The MIM patient list that receives the selected series. It must be on the server's list of allowed destinations. Ask your administrator which lists you may use. |
| `--modalities` | Yes | none | DICOM modality codes such as `MR`, `CT` or `PT`. Separate several with `;`, `,`, a space or `\`. Each modality is retrieved separately. With `CLOSEST_STUDY`, each request still gets only **one** study, the closest of any listed modality. For the closest study of each modality, submit one job per modality. |
| `--window-days` | No | `15` | A whole number from 0 up to the server limit (90 unless staff changed it). The window is the reference date plus or minus this many days, both ends included. |
| `--selection` | No | `REVIEW_IF_MULTIPLE` | `ALL_MATCHES`, `CLOSEST_STUDY` or `REVIEW_IF_MULTIPLE`. See [selection rules](how-it-works.md#how-studies-are-selected). |
| `--exclude-series` | No | none | Terms separated by `;`. A series whose description contains any term is not copied. Not case-sensitive. Each term is up to 64 characters. |
| `--final-op` | No | `COPY` | `COPY` or `MOVE`. Leave it at `COPY`. `MOVE` is switched off on this service by default, and it is never allowed when the staging list is the clinical list. |
| `--protocol` | No | none | An IRB or project number. Up to 64 characters. Recorded for audit only. |
| `--description` | No | none | Free text. Up to 512 characters. Recorded for audit only. |
| `--on-row-error` | No | `reject` | `reject` rejects the whole file if any row is bad. `skip` leaves bad rows out of the job. Skipped rows do not appear in the result files, so check that every request you expect is there. |
| `--max-concurrent` | No | server limit | A whole number of at least 1. Lowers the number of retrievals this job runs at the same time. A higher number than the server allows is lowered to the server limit, with a warning. |
| `--source` | No | server default | Where the images are retrieved from. Leave it out unless staff tell you otherwise. |
| `--staging-ae` | No | server default | The MIM receiver that takes the first copy of the images. Leave it out unless staff tell you otherwise. |
| `--staging-list` | No | server default | The MIM patient list where that receiver files the images. Leave it out unless staff tell you otherwise. |

Notes:

- `--destination` must be a different list from the staging list.
- The three location directives (`--source`, `--staging-ae`, `--staging-list`) accept only values on the
  server's allow-lists. The defaults are normally on the allow-lists; if not, the report says so. Tell your
  administrator.
- The server also checks that every named location exists in MIM. If one does not, the file is rejected. See
  [location errors](faq.md#location-errors).
- A location can be written as its name (an AE title or a patient list name) or as its MIM unique ID. When a name is
  ambiguous in MIM, the file is rejected and your administrator tells you which unique ID to write instead.

## Data columns

The header line names the columns. Order does not matter, and names are not case-sensitive. A column that is not
in this table is an error. Do not add your own columns.

| Column | Required | Format and limits |
|---|:-:|---|
| `request_id` | Yes | Your own label for the row. Letters, digits, `.`, `_` and `-`, 1 to 64 characters. Must be unique in the file (letter case ignored). It is the key in the result files. Start it with a letter or digit: a leading `-` gets an apostrophe in the result files, so joins on `request_id` would miss it. |
| `mrn` | Yes | Text, 1 to 32 letters or digits. Leading zeros are kept. Letter case is ignored, so `ab123` and `AB123` are the same patient. A value like `9.07953E+08` is rejected. |
| `reference_date` | Yes | The date you are centred on, written `yyyy-MM-dd` (for example `2025-03-12`). It cannot be in the future or before 1900-01-01. |
| `study_description_contains` | No | Keep only studies whose Study Description contains this text. Not case-sensitive. Up to 128 characters. Leave it blank for no filter. |
| `comment` | No | Free text for yourself. Up to 256 characters. It is not copied to the result files. |

Limits to keep in mind:

| Limit | Value |
|---|---|
| Rows (requests) in one file | 2,000 by default. The error message tells you the actual limit. Split bigger jobs. |
| File size | 10 MB |
| Window | 0 to 90 days either side, by default |

Overlapping windows for the same patient are merged into one retrieval, so several dates for one patient cost
little. See [how it works](how-it-works.md#what-happens-to-your-file).

## Spreadsheet warning

Spreadsheets quietly damage job files. Excel can:

- drop leading zeros, so an MRN that starts with zeros loses them and finds the wrong patient or none;
- turn long numbers into scientific notation (`9.07953E+08`), which cannot be undone;
- turn `2025-03-12` into a date and save it back as `3/12/2025` or `12/03/2025`, which is rejected.

Excel also adds commas to the end of short lines when it saves, for example `#MIM --owner=your-username,,,,`. That
is harmless: the service ignores them, so you do not need to remove them.

The safest way to write a job file is a text editor such as Notepad. If you prefer Excel for the table, follow the
steps in the next section exactly.

## Fill in the template

Download the [job template](../templates/job-template.csv). It has a directive line for the common settings, the
header row, and two example rows with made-up `SYNTH` MRNs. Every `<placeholder>` must be replaced.

### With a text editor

1. Save a copy of the template and rename it, for example `my-study.mimjob`. In Explorer, turn on
   **View > Show > File name extensions** first, so you rename the extension and not just the name.
2. Open it in Notepad. Replace each `<placeholder>` with your value.
3. Delete any directive you do not need. Keep the four required ones.
4. Replace the two example rows with your own, one request per row.
5. Save with **Encoding: UTF-8** (Notepad: File > Save As > Encoding).

### With Excel, table only

Use Excel for the long table of requests, and Notepad for everything above it. This keeps Excel away from your
directive lines.

1. Open a blank Excel workbook.
2. Select columns A to E, then right-click > **Format Cells** > **Text** > OK. Do this **before** you type or
   paste anything. It stops Excel from dropping leading zeros or changing dates.
3. Type the header line in row 1 (`request_id`, `mrn`, `reference_date`, `study_description_contains`, `comment`)
   and one request per row. Type dates as `2025-03-12`.
4. Choose **File > Save As** and pick **CSV UTF-8 (Comma delimited) (\*.csv)**. Do not pick plain "CSV".
5. Open the saved `.csv` in Notepad and copy everything.
6. Open your copy of the template in Notepad (see the steps above). Select the old header line and the example rows,
   and paste over them.
7. Save the file as UTF-8 with the `.mimjob` extension.

### With Excel, the whole template

Do this only if you must. Excel changes more than you type, so follow every step.

1. Choose **File > Open** in Excel and pick the template. Excel splits each line at the commas into columns.
2. Select columns A to E and set them to **Text** (right-click > **Format Cells** > **Text**). Excel has already
   turned the sample dates into real dates, so retype them, and every date you add, as `2025-03-12`.
3. Replace each `<placeholder>` and the example rows.
4. Choose **File > Save As** and pick **CSV UTF-8 (Comma delimited) (\*.csv)**. Do not pick plain "CSV".
5. Rename the saved file from `.csv` to `.mimjob`. The commas Excel adds to the end of lines are fine; leave them.

If you use more than one modality, write them with `;` between them (`MR;CT`). A comma also works, in a text editor
or in Excel.

## Check the file before you submit

The service checks every file when it arrives. The report in the **Rejected** folder lists every problem found at
that stage. Row problems are checked only once the directives and header are right, so a second report is possible. To avoid a round trip, ask your service administrator to check your file first. They can run
the same checks the service runs and also confirm that your destination list exists in MIM.

Look over these before you submit:

- The first line is `#!MIMJOB v1` and the directives come before the header.
- The destination is a list you are allowed to use.
- MRNs are text and still have their leading zeros.
- Dates are `yyyy-MM-dd` and not in the future.
- Each `request_id` appears once.
- The file is saved as UTF-8 and ends in `.mimjob`.

## Submit to the Inbox

Copy the file into the Inbox folder: `\\<server>\<share>\Inbox`. Your administrator gives you the real server
and share name. You can add files to the Inbox but not see what is in it. The file seems to vanish after the
service picks it up, and that is what you want to see.

What happens next:

1. The service waits until the file has stopped changing, then takes it. This usually happens within about 30
   seconds.
2. It checks the file. An identical file cannot be submitted twice: change something, such as `--job-name`, to run
   the same request again.
3. If the file fails a check, a report named after your file, ending in `.errors.txt`, appears in
   `\\<server>\<share>\Rejected`. The report lists every problem. The service keeps the rejected original in a
   private folder because it holds MRNs, so fix **your own copy** and put it in the Inbox again. The
   [FAQ](faq.md) explains each message.
4. If the file passes, the job starts. When it finishes, two result files appear in
   `\\<server>\<share>\Completed`. See [Reading the results](results.md).

Jobs take from minutes to hours. See [how long a job takes](faq.md#how-long-a-job-takes).
