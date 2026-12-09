# MIM VNA Retrieval: submitter documentation

This service pulls imaging studies from the hospital archive (the VNA) into a MIM patient list for research.
You tell it which patients and which dates you want in a small text file called a **job file**. You drop the file
in a shared folder. The service does the rest and writes result files you can open in Excel.

You do not need to know how MIM or the archive work. You only need to write the job file and read the results.

## What it does for you

- Finds each patient by MRN and looks for imaging within a number of days of the **reference date** you give.
- Picks the studies you asked for (the closest one, all of them, or "ask me if there is more than one").
- Copies the picked series into a MIM patient list that you name.
- Writes two result files that say exactly what was copied, what was skipped and why.

It never changes or deletes anything in the archive.

## Start here

1. Read [Writing a job file](submitter-guide.md) once. It lists every setting and column.
2. Copy a [template](../templates/job-template.csv) or one of the [worked examples](examples.md) and change it.
3. Put the finished file in the **Inbox** folder (see [Where to find things](#where-to-find-things)).
4. Wait for the result files in the **Completed** folder, or an error report in **Rejected**.
   The [results guide](results.md) explains every column.

If something goes wrong, the [FAQ](faq.md) lists each error message with the fix.

## Where to find things

Your administrator gives you the server and share name. Written with placeholders, the folders are:

| Folder | Path | What it is for |
|---|---|---|
| Inbox | `\\<server>\<share>\Inbox` | Drop your `.mimjob` file here. You can add files but not list them, so the file seems to vanish. That is normal. |
| Completed | `\\<server>\<share>\Completed` | Result files for finished jobs. |
| Rejected | `\\<server>\<share>\Rejected` | An error report for each file that failed its checks. |
| Docs | `\\<server>\<share>\Docs` | These pages. Open `index.html` in Edge or Chrome. |

## The pages

| Page | Read it when |
|---|---|
| [Writing a job file](submitter-guide.md) | You are about to write or fix a job file. |
| [Worked examples](examples.md) | You want a file to copy: closest MR study, all CT in a window, or a patient with several dates. |
| [Reading the results](results.md) | A job has finished and you want to know what each status, reason and column means. |
| [FAQ and common errors](faq.md) | A file was rejected, a request needs review, or you wonder how long it takes. |
| [How it works](how-it-works.md) | You want the plain-language story from file to result, and the rules for choosing studies. |

## Privacy

Job files contain MRNs, so treat them like any other patient list. The result files do **not** contain MRNs.
They use your `request_id` values instead. They still hold study dates and UIDs, so handle them as research data.
The documentation examples use made-up MRNs that start with `SYNTH`. Never put real patient identifiers in a document, ticket or email.
