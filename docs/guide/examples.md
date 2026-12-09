# Worked examples

Three complete job files you can copy and change. Each one is valid as it stands, except that the MRNs are made-up
`SYNTH` values and `your-username` is a placeholder. Replace those, and the destination if you need a different
list, before you submit. The [job template](../templates/job-template.csv) is a blank version of the same thing.

Before you use one, read [Writing a job file](submitter-guide.md). To read what comes back, see
[Reading the results](results.md).

## Example 1: the closest MR study

**Goal:** for each patient, one MR study: the one nearest the reference date, within 30 days either side.

[Download closest-mr-study.mimjob](../../examples/closest-mr-study.mimjob)

```text
#!MIMJOB v1
#
# Worked example 1: the closest MR study to each reference date.
# The MRNs are made-up SYNTH values. Replace them with your own.
#
#MIM --job-name=Closest-MR-Example
#MIM --owner=your-username
#MIM --protocol=IRB-REPLACE-ME
#MIM --description=One MR study per request: the one closest to the reference date
#MIM --destination=Temp Patient List
#MIM --modalities=MR
#MIM --window-days=30
#MIM --selection=CLOSEST_STUDY
#MIM --exclude-series=localizer;Screen Save
#
request_id,mrn,reference_date,study_description_contains,comment
CMR-001,SYNTH0001,2025-03-12,,baseline MRI
CMR-002,SYNTH0002,2025-06-30,BRAIN,only brain studies
CMR-003,SYNTH0003,2024-11-05,,
```

What to notice:

- `--selection=CLOSEST_STUDY` copies one study per request, even if the window holds several. The others get the
  reason `NOT_CLOSEST_STUDY` in `series.csv`.
- `--exclude-series` leaves out localizer and screen-save series. The match ignores letter case and only needs
  the term to appear somewhere in the series description.
- Row `CMR-002` has `study_description_contains` set to `BRAIN`. Only studies whose Study Description contains the
  word BRAIN are considered for that row. The other rows have no filter.
- The `comment` column is for you. It is not copied to the result files.
- There are three requests for three patients, so the service makes three retrievals.

## Example 2: all CT studies in a window

**Goal:** every CT study within 7 days of each reference date, not just one.

[Download all-ct-in-window.mimjob](../../examples/all-ct-in-window.mimjob)

```text
#!MIMJOB v1
#
# Worked example 2: every CT study inside a short window around each reference date.
# The MRNs are made-up SYNTH values. Replace them with your own.
#
#MIM --job-name=All-CT-Example
#MIM --owner=your-username
#MIM --protocol=IRB-REPLACE-ME
#MIM --description=All CT studies within 7 days either side of the reference date
#MIM --destination=Temp Patient List
#MIM --modalities=CT
#MIM --window-days=7
#MIM --selection=ALL_MATCHES
#MIM --on-row-error=skip
#
request_id,mrn,reference_date,study_description_contains,comment
CT-001,SYNTH0004,2025-02-10,,simulation CT
CT-002,SYNTH0005,2025-05-21,CHEST,chest studies only
CT-003,SYNTH0006,2024-09-14,,
```

What to notice:

- `--selection=ALL_MATCHES` copies every study left in the window, so a patient with a planning CT and a repeat CT
  in the window gets both.
- `--window-days=7` makes a short window. The window is the reference date plus or minus 7 days, both ends
  included, so 15 days in all.
- `--on-row-error=skip` means a bad row does not sink the whole file. The service leaves that row out. It does
  not appear in the result files, so you will not be told unless you look. Without this directive the default
  is `reject`: one bad row rejects the whole file, and the report names the row. Use `skip` with care, and check
  that `requests.csv` has a row for every request you expect.
- Row `CT-002` filters on `CHEST`, so only studies with CHEST in the Study Description are copied.

## Example 3: a patient with several reference dates

**Goal:** one patient with three reference dates, the closest MR study around each.

[Download multi-reference-patient.mimjob](../../examples/multi-reference-patient.mimjob)

```text
#!MIMJOB v1
#
# Worked example 3: one patient with several reference dates, closest MR study for each.
# The MRNs are made-up SYNTH values. Replace them with your own.
#
#MIM --job-name=Multi-Reference-Example
#MIM --owner=your-username
#MIM --protocol=IRB-REPLACE-ME
#MIM --description=One patient, three reference dates, closest MR
#MIM --destination=Temp Patient List
#MIM --modalities=MR
#MIM --window-days=15
#MIM --selection=CLOSEST_STUDY
#
# SYNTH0007 has three requests. The first two windows overlap, so the service
# retrieves them together. Each request still picks its own closest study.
request_id,mrn,reference_date,study_description_contains,comment
MR7-baseline,SYNTH0007,2025-01-10,,baseline
MR7-week2,SYNTH0007,2025-01-24,,two weeks later
MR7-month8,SYNTH0007,2025-09-02,,follow-up
```

What to notice:

- `--modalities=MR` keeps this to one modality. With `CLOSEST_STUDY` each request gets exactly **one** study.
  If you list several modalities (`MR;CT`), that one study is the closest of **any** of them, so you get the
  closest MR **or** the closest CT, not both. To get the closest MR and the closest CT, submit two jobs, one
  per modality.
- The first two requests are 14 days apart, with a 15-day window, so their windows overlap. The service merges
  them into one retrieval. The third request is months later, so it has its own. That makes two retrievals
  for three requests.
- Each request only considers series inside **its own** window. The first window runs from 2024-12-26 to
  2025-01-25 and the second from 2025-01-09 to 2025-02-08. A study dated 2025-01-20 is inside both, so both
  requests see it. Each ranks it by its own distance from its own reference date.
- If one series is chosen by two requests, it is copied once. It appears under both `request_id` values in
  `series.csv`.
- Give every row its own `request_id`, even for the same patient. Result files carry no MRN, so
  `request_id` is the only way to tell the rows apart.

## Make your own

1. Download the example closest to what you need.
2. Rename it, for example `my-study.mimjob`. Make sure it ends in `.mimjob`, not `.mimjob.txt`.
3. Change `--job-name`, `--owner`, `--protocol` and `--destination`.
4. Replace the example rows with your requests.
5. Save as UTF-8 and put it in the Inbox. See [how to submit](submitter-guide.md#submit-to-the-inbox).

The larger pilot example, [brain-mri-pilot.mimjob](../../examples/brain-mri-pilot.mimjob), shows more
directives, including `--protocol`, `--description` and `--final-op`.
