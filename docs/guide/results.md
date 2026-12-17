# Reading the results

When a job finishes, the service writes two CSV files into the **Completed** folder
(`\\<server>\<share>\Completed`). Open them in Excel or any text editor. This page explains the files, every column,
and every status and reason you will see.

## The result files

| File | What is in it |
|---|---|
| `<job id>_<job name>.requests.csv` | One row per request in your file: its status, its window, how many studies matched and how many series were selected. |
| `<job id>_<job name>.series.csv` | One row per series the service looked at, whether it was copied or not, with the reason. |

- The job id is the service's own number for your job, padded with zeros to at least six digits. For example, a job named `GBM-MRI-Pilot-01` with id 42 gives
  `000042_GBM-MRI-Pilot-01.requests.csv` and `000042_GBM-MRI-Pilot-01.series.csv`.
- Files appear only when they are complete. You never see a half-written file.
- **The files do not contain MRNs.** Join them to your own file on `request_id`.
- Text that starts with `=`, `+`, `-` or `@` gets a leading apostrophe so Excel does not run it as a formula.
- Your original job file is not kept in these folders. Keep your own copy.

Sample `requests.csv` for a job with three requests, using the default `REVIEW_IF_MULTIPLE` rule:

```csv
request_id,line,reference_date,window_start,window_end,status,matched_studies,selected_series,message
S-001,12,2025-03-12,2025-02-25,2025-03-27,COMPLETED,1,12,1 of 1 studies selected (12 series).
S-002,13,2025-06-30,2025-06-15,2025-07-15,NO_MATCH,0,0,No eligible series in the window after filters.
S-003,14,2024-11-05,2024-10-21,2024-11-20,REVIEW_REQUIRED,2,0,2 studies in the window; choose one and resubmit with study_description_contains or --selection=CLOSEST_STUDY.
```

Sample `series.csv` rows for the first and third requests:

```csv
request_id,study_date,study_instance_uid,series_instance_uid,modality,study_description,series_description,selected,reason,copy_status,mim_copy_job_id
S-001,2025-03-10,1.2.3.4.5.1001,1.2.3.4.5.1001.1,MR,BRAIN W WO CONTRAST,T1 AXIAL,1,SELECTED,FINISHED,5501
S-001,2025-03-10,1.2.3.4.5.1001,1.2.3.4.5.1001.2,MR,BRAIN W WO CONTRAST,localizer,0,EXCLUDED_SERIES_DESCRIPTION,,
S-003,2024-11-02,1.2.3.4.5.2001,1.2.3.4.5.2001.1,MR,BRAIN,T1 AXIAL,0,REVIEW_MULTIPLE_STUDIES,,
S-003,2024-11-19,1.2.3.4.5.2002,1.2.3.4.5.2002.1,MR,BRAIN FOLLOW UP,T1 AXIAL,0,REVIEW_MULTIPLE_STUDIES,,
```

## Job statuses

A job is one file. Its status says where it is, or how it ended. You do not see the job status in the result files.
Your administrator can look it up. The result files appear when the job has finished.

| Status | Meaning |
|---|---|
| `VALIDATED` | The file was accepted. Nothing has been sent to MIM yet. |
| `RUNNING` | Work is under way: retrieving from the archive, selecting or copying. |
| `COMPLETED` | Every request finished without a failure and without needing review, and no copy finished with an unlisted-series warning. |
| `COMPLETED_WITH_ISSUES` | The job finished, but at least one request is `FAILED` or `REVIEW_REQUIRED`, or at least one copy finished with the warning that MIM's job history lists fewer series than were requested. Open `requests.csv` and look at the `status` and `message` columns. A request with only that warning stays `COMPLETED`; its message says which series to verify at the destination. |
| `CANCELLED` | The job was cancelled by an administrator before it finished. |

A `COMPLETED` job can still contain requests with status `NO_MATCH`. No images in the window is an answer, not an
error.

## Request statuses

A request is one row of your file. The `status` column of `requests.csv` holds one of these.

| Status | Meaning | What to do |
|---|---|---|
| `PENDING` | Waiting for its retrieval from the archive. | Wait. You will not normally see this in a final file. |
| `COPYING` | Series were selected and are being copied to your destination list. | Wait. You will not normally see this in a final file. |
| `COMPLETED` | Every selected series was copied to the destination. | Nothing. Check `selected_series` for the count. |
| `NO_MATCH` | No series were left in the window after your filters. | Check the MRN, the modality, the dates and your `study_description_contains` text. See the [FAQ](faq.md#no-studies-were-found). |
| `REVIEW_REQUIRED` | The service would not decide on its own, and copied nothing for this request. | Read `message`, and see [why a request needs review](faq.md#why-a-request-needs-review). |
| `FAILED` | A retrieval or a copy failed. | Read `message`. Ask your administrator to look at it. See the [FAQ](faq.md#a-request-failed). |
| `CANCELLED` | The job was cancelled before this request finished. Series already sent to MIM (`copy_status` `SUBMITTED`) may still arrive in your destination. | Ask your administrator to verify what arrived before submitting the rows again. |

## Selection reasons

Every row of `series.csv` has a `reason`. It says why that series was or was not copied. Only the reason
`SELECTED` means the series went to your destination. For how the rules are applied, read
[how studies are selected](how-it-works.md#how-studies-are-selected).

| Reason | Copied | Meaning |
|---|:-:|---|
| `SELECTED` | Yes | The series was copied to your destination. |
| `NO_STUDY_DATE` | No | MIM reported no usable study date, so the series cannot be placed in any window. |
| `PATIENT_ID_MISMATCH` | No | The series carries a Patient ID that is different from your MRN. The whole request goes to review. |
| `MISSING_PATIENT_ID` | No | MIM reported no Patient ID, so the series cannot be confirmed as this patient. The whole request goes to review. |
| `HELD_PATIENT_ID_MISMATCH` | No | This series was fine, but another series in the same request had a missing or different Patient ID. Nothing in the request is copied. |
| `REVIEW_NO_STUDY_UID` | No | A series in this request has no Study Instance UID, so studies cannot be told apart. Nothing in the request is copied. |
| `EXCLUDED_SERIES_DESCRIPTION` | No | The series description matched a term in your `--exclude-series` directive. |
| `STUDY_DESCRIPTION_FILTER` | No | The study did not contain your `study_description_contains` text. |
| `NOT_CLOSEST_STUDY` | No | With `CLOSEST_STUDY`, another study was nearer to the reference date. |
| `REVIEW_MULTIPLE_STUDIES` | No | With `REVIEW_IF_MULTIPLE`, the window held more than one study, so nothing was copied. |

A series is listed under a request only when its study date falls inside that request's own window. The
exception is `NO_STUDY_DATE`: such series are listed under every request that shares the retrieval, and they
are skipped without sending the request to review. Check `NO_STUDY_DATE` rows: a relevant series may have
been skipped.

## Columns in requests.csv

One row per request. Dates are written `yyyy-MM-dd`.

| Column | Meaning |
|---|---|
| `request_id` | Your `request_id` from the job file. Use it to join to your own data. |
| `line` | The line number of this request in your job file, counting every line, including comments. |
| `reference_date` | The reference date from your file. |
| `window_start` | First day of the window: the reference date minus `--window-days`. |
| `window_end` | Last day of the window: the reference date plus `--window-days`. |
| `status` | The request status. See [request statuses](#request-statuses). |
| `matched_studies` | The number of distinct studies still in contention after the filters. Blank if selection never ran for this request, for example when its retrieval failed or was cancelled. |
| `selected_series` | The number of series chosen to be copied. Blank when selection never ran, as for `matched_studies`. |
| `message` | A sentence in plain words about the outcome. For a review or a failure it says what happened. |

## Columns in series.csv

One row per series considered. It has no MRN. Join to `requests.csv` on `request_id`.

| Column | Meaning |
|---|---|
| `request_id` | The request that considered this series. The same series appears under each request whose window contains it. |
| `study_date` | The study date MIM reported. Blank when MIM reported none. |
| `study_instance_uid` | The DICOM Study Instance UID. Blank if MIM did not report one. |
| `series_instance_uid` | The DICOM Series Instance UID. |
| `modality` | The modality code, for example `MR` or `CT`. |
| `study_description` | The Study Description as stored in the image. |
| `series_description` | The Series Description as stored in the image. |
| `selected` | `1` if the series was selected to be copied, `0` if not. |
| `reason` | Why. See [selection reasons](#selection-reasons). |
| `copy_status` | How the copy to the destination ended. Blank for series that were not selected. See the table below. |
| `mim_copy_job_id` | MIM's own job number for the copy. Blank for series that were not selected. Give this to your administrator if a copy needs investigating. |

Values of `copy_status` for a selected series:

| Value | Meaning |
|---|---|
| `FINISHED` | The series arrived in the destination list. |
| `FAILED` | The copy failed. The request is `FAILED` and its `message` says why. |
| `CANCELLED` | The copy was cancelled before it was sent. |

Other values (`PENDING`, `SUBMITTED`, `UNKNOWN`) mean the copy had not finished when the file was written. In a
cancelled job, `SUBMITTED` series were already sent to MIM and may still arrive. Otherwise this should not
happen in a final file; if you see one, ask your administrator.

## Where the images are

Copied series are in the destination list you named. The first copy of the **whole window** also sits in the
staging list, including series that were later excluded or not selected. Selection only controls what goes on
to your destination. See [how it works](how-it-works.md#what-happens-to-your-file).
