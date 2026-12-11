# How it works

This page tells the story of a job from file to result, and explains the rules the service uses to choose studies.
You do not need it to write a job file, but it helps you predict what you will get.

## What happens to your file

```mermaid
flowchart TD
    A[You put a .mimjob file in the Inbox] --> B{Does it pass the checks?}
    B -- No --> C[Error report in the Rejected folder]
    B -- Yes --> D[Job accepted]
    D --> E[Overlapping windows are merged into retrievals]
    E --> F[Each retrieval pulls studies from the archive into a staging list in MIM]
    F --> G[Selection rules choose the series for each request]
    G --> H[Chosen series are copied to your destination list]
    H --> I[Result files appear in the Completed folder]
```

In words:

1. **You drop the file.** The service takes it once it has stopped changing.
2. **Checks.** The service checks the format, every directive and every row. It also checks that your destination
   and the other locations exist in MIM. If anything is wrong, it writes a report in **Rejected** and stops. It
   lists every problem found at that stage; row problems are checked only once the directives and header are
   right, so a second report is possible. An identical file cannot be submitted twice.
3. **Planning.** For each patient and each modality, the service draws a window around every reference date: the
   date plus or minus `--window-days`. Windows that touch or overlap are merged into one retrieval, up to 120 days
   long by default (staff can change this), so the same study is not fetched twice.
4. **Retrieval.** Each retrieval asks MIM to pull matching studies from the archive. They go into a **staging
   list**, a shared MIM patient list that staff look after. The service asks for the patient's MRN, the modality
   and the date range, and for nothing else. Retrievals run one at a time by default.
5. **Selection.** When every retrieval for a request has finished, the service applies the selection rules
   below to the series that arrived, and records a reason for each series.
6. **Copy.** The chosen series are copied from the staging list to your destination list, one series per copy,
   up to two copies at once.
   If two requests choose the same series, it is copied once.
7. **Results.** When every request has finished, the service writes the two result files into **Completed**.

The whole window is pulled into the staging list, even series that are later excluded or not chosen. Selection
only controls what reaches your destination. With the default `COPY`, the staging copy stays where it is.

## The life of a request

Each row of your file is a **request**. A request moves through these states. The job is
`COMPLETED_WITH_ISSUES` if any request ended `FAILED` or `REVIEW_REQUIRED`, or if any copy finished with the warning
that MIM's job history lists fewer series than were requested (the request itself stays `COMPLETED`), and `COMPLETED`
otherwise. The
[results guide](results.md#request-statuses) describes each state.

```mermaid
stateDiagram-v2
    [*] --> PENDING
    PENDING --> COPYING: studies chosen
    PENDING --> NO_MATCH: nothing left after filters
    PENDING --> REVIEW_REQUIRED: service will not choose
    PENDING --> FAILED: retrieval failed
    COPYING --> COMPLETED: every copy finished
    COPYING --> FAILED: a copy failed
    PENDING --> CANCELLED: job cancelled
    COPYING --> CANCELLED: job cancelled
    NO_MATCH --> [*]
    REVIEW_REQUIRED --> [*]
    COMPLETED --> [*]
    FAILED --> [*]
    CANCELLED --> [*]
```

## How studies are selected

A request only looks at series whose study date falls **inside its own window**, even if the retrieval covered a
wider, merged window. The service then works through these steps in order.

1. **Patient identity.** Every series must carry a Patient ID that matches the MRN in your row. Letter case is
   ignored. If any series has no Patient ID, or a different one, the whole request goes to
   `REVIEW_REQUIRED` and nothing is copied. This catches the archive returning a different patient than you
   asked for. It cannot catch a wrong MRN in your file: if the MRN you typed belongs to someone else, their
   images are copied. Check your MRNs before you submit.
2. **Excluded series.** Series whose description contains any `--exclude-series` term are dropped.
3. **Study description filter.** If the row has `study_description_contains`, series from studies whose description
   does not contain that text are dropped.
4. **Study identity.** If any remaining series has no Study Instance UID, studies cannot be told apart, so the
   request goes to `REVIEW_REQUIRED` and nothing is copied.
5. **Ranking.** The remaining studies are ranked by how close their date is to the reference date. If two are
   equally close, the one on or before the reference date comes first, then the one with the earlier time.
6. **Your rule.** The `--selection` directive decides how many studies are copied.

| Rule | What is copied |
|---|---|
| `ALL_MATCHES` | Every remaining study in the window. |
| `CLOSEST_STUDY` | Only the top-ranked study: one study per request, even when you list several modalities. |
| `REVIEW_IF_MULTIPLE` | The study, if there is exactly one. If there are several, nothing is copied and the request goes to `REVIEW_REQUIRED`. This is the default. |

If no studies are left after the filters, the request ends as `NO_MATCH`.

All series that are considered get a row in `series.csv` with the reason. See
[selection reasons](results.md#selection-reasons).

## What the service does not do

- It does not read or change the images themselves.
- It does not delete anything from the archive.
- It does not copy a series to your destination unless it passed every step above.
- It does not put MRNs in the result files.
