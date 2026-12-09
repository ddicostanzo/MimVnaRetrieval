# R1: Transfer state transitions are not compare-and-swap (double submit)

## Problem
**Actual:** two engine instances can claim and POST the same PENDING transfer. This happens if the single-instance
lock's session drops mid-tick and a second instance takes the lock while the first is still working from its
PENDING list. A cancel that lands after the PENDING list was read is also ignored, and the transfer is still
POSTed. Stale writers can overwrite newer transfer states.
**Expected:** a transfer is claimed by at most one submitter, a transfer whose job has a cancel request is never
submitted, and no transition overwrites a state it did not start from.

## Root cause (confidence HIGH)
Every transfer-state `UPDATE` in `Repository` except `RevertSubmitAsync` matched on `TransferId` only.
`GetDuePendingTransfersAsync` is a plain read with no lock, and the applock is checked only once per tick, so
nothing serialised the read-then-claim sequence. Prior H3 added the applock but not a database-level guard.

## Evidence (Pass 1)
- Per-transition map: BeginSubmit (from PENDING), MarkSubmitted (from UNKNOWN: submit and reconcile),
  MarkTerminal (from SUBMITTED when polling, from UNKNOWN when submitting or reconciling), Requeue (from UNKNOWN).
  No caller relies on the unconditional behaviour.
- `UX_Transfer_MimJobId` only stops one MIM job ID being attached to two rows; it does not stop two POSTs.
- Red feedback loop: calling `BeginSubmitAsync` twice gave `Attempts = 2` (expected 1).

## Fix
- `BeginSubmitAsync` now returns `bool`. It claims the row only when `Status = 'PENDING'` and the job has
  `CancelRequested = 0`. `Orchestrator.SubmitPendingAsync` skips the POST when the claim fails.
- `MarkSubmittedAsync` and `RequeueAsync` require `Status = 'UNKNOWN'`. `MarkTerminalAsync` requires
  `Status IN ('UNKNOWN','SUBMITTED')`. Each returns `bool`.

## Tests (`tests/MimVnaRetrieval.Tests/TransferStateGuardTests.cs`, LocalDB)
- `BeginSubmit_claims_a_pending_transfer_once`: red before the fix (Attempts 2), green after.
- `BeginSubmit_refuses_a_transfer_whose_job_has_a_cancel_request`
- `MarkSubmitted_only_applies_to_an_in_flight_submission` (PENDING / SUBMITTED / CANCELLED)
- `MarkTerminal_does_not_overwrite_a_pending_or_terminal_transfer` (PENDING / FINISHED / CANCELLED)
- `Requeue_only_applies_to_an_in_flight_submission`
- `MarkTerminal_still_closes_in_flight_transfers` (regression: UNKNOWN / SUBMITTED)

## Remaining gaps
- ~~A guard on the source state alone does not stop a stale instance acting on a row that another instance has
  since re-claimed (UNKNOWN -> PENDING -> UNKNOWN).~~ Closed in the follow-up pass: `BeginSubmitAsync` returns a
  per-claim `ClaimToken` (GUID, column added by `sql/002_hardening.sql`) and every later transition requires it.
  `Attempts` could not serve as the token because `RevertSubmitAsync` decrements it, so two claims could carry the
  same attempt number. Test: `A_stale_claim_cannot_complete_a_newer_claim_of_the_same_row` (mutation-checked).
- ~~The applock is still checked only once per tick.~~ Closed: `SubmitPendingAsync` calls `EnsureHeldAsync` before
  every POST. Test: `Losing_the_engine_lock_mid_pass_stops_further_submissions`.
- The orchestrator ignores the new `bool` results of the transitions after Begin. They are available for
  logging or audit.

## Acceptance
- [x] A transfer is claimed at most once; cancelled jobs are never claimed.
- [x] No transition overwrites PENDING or a terminal state.
- [x] All new tests pass; existing behaviour for in-flight transfers is unchanged.
