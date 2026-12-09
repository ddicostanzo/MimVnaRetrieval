# R5: One malformed reference_date blocks all intake

## Problem
**Actual:** `reference_date` had no lower bound. A typo such as `0225-03-01` passed validation and then failed
later. Near year 1, `WindowPlanner`'s `AddDays(-window)` threw `ArgumentOutOfRangeException`. Below 1753, Dapper's
`DateTime` parameter overflowed SQL `datetime` in `CreateJobAsync`. `IntakeWorker.IngestProcessingAsync` had no
per-file error handling (prior L4), so the exception ended the cycle: the file stayed in Processing, was retried
every poll, and blocked every file sorted after it. The CLI's `validate` crashed on the same input.
**Expected:** such dates are row errors, and one failing file never blocks the others.

## Root cause (confidence HIGH)
A missing validation floor, combined with an intake loop whose only catch wrapped the whole cycle.

## Evidence (Pass 1)
- The parser entry point is `JobFileParser.Parse(text, ServiceOptions)`, which is pure and testable.
- No other check (`MaxWindowDays`, merged window) looks at how old a date is.
- The only per-file catch was around location resolution. `Reject` can itself throw `IOException`.
- Red feedback loop: all four old dates (`0001-01-05`, `0225-03-01`, `1752-12-31`, `1899-12-31`) parsed as valid.

## Fix
- `JobFileParser.MinReferenceDate = 1900-01-01`. Earlier dates are a row error that names the date and suggests a
  typo. 1900 minus the largest window stays inside SQL `datetime`.
- `IntakeWorker.ProcessEachAsync` isolates each file:
  - shutdown cancellation propagates;
  - `SqlException`, `IOException`, `TimeoutException`, `HttpRequestException` and `UnauthorizedAccessException`
    are treated as transient: the file is logged and left for the next cycle;
  - anything else rejects that one file, with a generic report that includes no exception text, so nothing from
    the file is echoed. The full exception goes to the event log.
  - A failure inside `Reject` is caught and retried on the next cycle.

## Tests
- `tests/MimVnaRetrieval.Tests/JobFileReferenceDateTests.cs`: four old dates rejected (red before, green after),
  and the earliest accepted date plans without overflow at the maximum window.
- `tests/MimVnaRetrieval.Tests/IntakeIsolationTests.cs` (new seam): a failing file doesn't block later files and
  is reported as permanent; an I/O failure is transient; shutdown cancellation propagates.

## Not covered
- ~~There is no size cap before `ReadAllBytesAsync`.~~ Closed in the follow-up pass: 10 MB cap checked before reading.
- ~~A transient failure that persists is logged every poll.~~ Closed: `RepeatedFailureLog` logs the 1st, 2nd, 4th,
  8th... consecutive failure per file, with the count.
