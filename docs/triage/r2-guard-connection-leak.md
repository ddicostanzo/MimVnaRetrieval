# R2: SingleInstanceGuard leaks its connection when acquisition fails

## Problem
**Actual:** in `SingleInstanceGuard.EnsureHeldAsync`, the freshly opened non-pooled connection is disposed only
when `sp_getapplock` returns a negative code. On a `SqlException` the catch disposes `_cn` (always null at that
point) instead of the new connection. On cancellation or any other exception, nothing is cleaned up. If the
server granted the lock before the client-side failure, this instance's own orphaned session holds it, and the
instance logs "Another instance holds the lock" and idles until GC finalises the connection.
**Expected:** every failed attempt closes its session.

## Root cause (confidence HIGH)
The local connection had no `finally`. The cleanup in the catch block disposed the wrong variable.
(The review called the method `TryAcquireAsync`; it is `EnsureHeldAsync`.)

## Evidence (Pass 1)
- Exit-path table: OpenAsync failure, cancellation during `sp_getapplock`, `SqlException` during `sp_getapplock`
  and a failed `rc` cast all leaked `cn`. Only the `rc < 0` path disposed it.
- Callers (Orchestrator, IntakeWorker) catch cancellation only at shutdown and retry other errors on the next cycle.
- Red feedback loop: cancelling exactly when `sp_getapplock` runs (hooked through SqlClient's
  DiagnosticListener) left 1 session tagged with the test's Application Name after `DisposeAsync` (expected 0).

## Fix
`cn` is declared before the `try`. Ownership passes to `_cn` only once the lock is granted (`cn = null`), and the
`finally` disposes `cn` on every other exit. The `rc < 0` path no longer disposes it separately.

## Tests (`tests/MimVnaRetrieval.Tests/SingleInstanceGuardTests.cs`, LocalDB)
- `Cancelled_acquisition_closes_its_session`: red before the fix (1 session), green after. The test also asserts
  the hook fired, so it cannot pass without exercising the failure path.
- `Only_one_guard_holds_the_lock_and_it_is_released_on_dispose` (regression for the guard's main purpose).

## Acceptance
- [x] No session survives a failed or cancelled acquisition.
- [x] Mutual exclusion and hand-off on dispose still work.
