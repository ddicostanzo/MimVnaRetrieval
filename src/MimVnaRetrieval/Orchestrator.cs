using System.Text.Json;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval;

/// <summary>
/// The engine: a hosted service that moves every transfer, request and job through its state machine. All state
/// lives in SQL Server, so the service can stop and restart at any point. Every EnginePollSeconds, and only while
/// this instance holds the engine lock (<see cref="SingleInstanceGuard"/>), one tick runs these passes in order:
///   1. apply cancellations: pending work of jobs flagged CancelRequested is cancelled; transfers already submitted to MIM keep running;
///   2. poll SUBMITTED transfers: FINISHED, failed in MIM, or still unfinished after the stall limit (then FAILED);
///   3. reconcile UNKNOWN transfers (outcome of the POST was uncertain), see below;
///   4. submit pending VNA retrievals, limited by MaxConcurrentRetrievals and the job's --max-concurrent;
///   5. select series for requests whose retrievals are all terminal (<see cref="SelectionEngine"/>) and queue copy transfers;
///   6. submit pending copy transfers (staging list to destination), limited by MaxConcurrentCopies;
///   7. close requests whose copy transfers are all terminal;
///   8. close jobs with no open requests or active transfers, then write result files.
/// Reconciliation looks at MIM's recent activity for jobs created by the API rule. A MIM job is adopted (the transfer
/// becomes SUBMITTED) only if every series it lists fits the transfer, it is not attached to another transfer, and no
/// other UNKNOWN transfer fits it. If a job might be this transfer's but cannot be attributed yet (possible &gt; 0),
/// the transfer is held, never resubmitted, and FAILED for manual review once it is older than the stall limit.
/// Only when nothing fits, and the transfer is older than ReconcileGraceMinutes, is it requeued for resubmission,
/// up to MaxSubmitAttempts submissions, after which it is FAILED.
/// </summary>
public sealed class Orchestrator : BackgroundService
{
    private const string ApiRulePrefix = "MIM Assistant API Rule Transfer";
    private static readonly string[] AllMimStatuses =
        { "WAITING", "RUNNING", "STUDY_ARCHIVE_WAIT", "RETRY_ON_FAIL", "FINISHED", "FAILED", "CANT_RETRY", "REJECTED", "CANCELLED" };
    private static readonly HashSet<string> MimFailed = new(StringComparer.OrdinalIgnoreCase) { "FAILED", "CANT_RETRY", "REJECTED", "CANCELLED" };

    private readonly ServiceOptions _opt;
    private readonly Repository _repo;
    private readonly MimAssistantClient _mim;
    private readonly ResultWriter _writer;
    private readonly SingleInstanceGuard _guard;
    private readonly ILogger<Orchestrator> _log;
    private readonly Dictionary<long, JobRecord> _jobCache = new();

    /// <summary>Set when MIM refuses submissions outright (token/auth/throttling); both submit passes wait until then.</summary>
    private DateTimeOffset _submitPausedUntil = DateTimeOffset.MinValue;
    private static readonly TimeSpan SubmitPause = TimeSpan.FromMinutes(5);

    /// <summary>Creates the engine with the services it drives. Nothing runs until the host starts it.</summary>
    /// <param name="opt">Service settings; <c>Value</c> is read once.</param>
    /// <param name="repo">Database access for jobs, requests and transfers.</param>
    /// <param name="mim">Client for the MIM Assistant API.</param>
    /// <param name="writer">Writes result files for finished jobs.</param>
    /// <param name="guard">Single-instance lock; the tick runs only while it is held.</param>
    /// <param name="log">Logger for engine events.</param>
    public Orchestrator(IOptions<ServiceOptions> opt, Repository repo, MimAssistantClient mim, ResultWriter writer,
                        SingleInstanceGuard guard, ILogger<Orchestrator> log)
    {
        _guard = guard;
        _opt = opt.Value;
        _repo = repo;
        _mim = mim;
        _writer = writer;
        _log = log;
    }

    /// <summary>
    /// Waits 5 seconds, then runs one tick every EnginePollSeconds until the host stops. A tick is skipped when this instance
    /// does not hold the engine lock. An exception in a tick is logged and the loop carries on with the next one.
    /// </summary>
    /// <param name="ct">Host shutdown token; cancellation ends the loop quietly.</param>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            _jobCache.Clear();
            try { if (await _guard.EnsureHeldAsync(ct)) await TickAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Engine tick failed; retrying next cycle."); }

            try { await Task.Delay(TimeSpan.FromSeconds(_opt.EnginePollSeconds), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        await ApplyCancellationsAsync(ct);
        await PollSubmittedAsync(ct);
        await ReconcileUnknownAsync(ct);
        await SubmitPendingAsync("RETRIEVE", _opt.MaxConcurrentRetrievals, ct);
        await RunSelectionAsync(ct);
        await SubmitPendingAsync("COPY", _opt.MaxConcurrentCopies, ct);
        await CloseRequestsAsync(ct);
        await CloseJobsAsync(ct);
    }

    private async Task<JobRecord?> JobAsync(long jobId, CancellationToken ct)
    {
        if (_jobCache.TryGetValue(jobId, out var j)) return j;
        j = await _repo.GetJobAsync(jobId, ct);
        if (j is not null) _jobCache[jobId] = j;
        return j;
    }

    /// <summary>
    /// Runs one item's work so that an unexpected failure is logged and the loop moves on to the next item,
    /// instead of aborting the whole tick (and every later step) for as long as that item exists.
    /// </summary>
    private async Task IsolateAsync(string what, Func<Task> work, CancellationToken ct)
    {
        try { await work(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.LogError(ex, "{What} failed; continuing with the next item.", what); }
    }

    /// <summary>How <see cref="MarkSubmittedOrFlagConflictAsync"/> left a transfer.</summary>
    private enum SubmitMark
    {
        /// <summary>The transfer is SUBMITTED with the MIM job IDs.</summary>
        Marked,
        /// <summary>The row was no longer UNKNOWN under this claim (a stale writer); nothing was written.</summary>
        Refused,
        /// <summary>Another transfer already tracks the first job ID; the transfer was failed for manual review.</summary>
        Conflict
    }

    /// <summary>
    /// UNKNOWN -> SUBMITTED with the given MIM job IDs. With <paramref name="reconciledDetail"/> (an adoption by
    /// reconciliation) the mark and a RECONCILED audit event are written in one transaction. If MIM returned a job ID that
    /// another transfer already tracks (unique index), the transfer is failed for manual review rather than left UNKNOWN,
    /// where it could eventually be resubmitted: the FAILED mark commits first and MIM_JOB_ID_CONFLICT is audited after it.
    /// </summary>
    private async Task<SubmitMark> MarkSubmittedOrFlagConflictAsync(TransferRecord t, IReadOnlyList<string> jobIds, string? reconciledDetail,
        CancellationToken ct)
    {
        var additional = jobIds.Count > 1 ? string.Join(",", jobIds.Skip(1)) : null;
        try
        {
            var marked = reconciledDetail is null
                ? await _repo.MarkSubmittedAsync(t.TransferId, t.ClaimToken, jobIds[0], additional, ct)
                : await _repo.MarkReconciledWithAuditAsync(t.JobId, t.TransferId, t.ClaimToken, jobIds[0], additional, reconciledDetail, ct);
            if (marked) return SubmitMark.Marked;
            _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer UNKNOWN under this claim; MIM job {MimJobId} was not recorded on it.",
                t.JobId, t.TransferId, jobIds[0]);
            return SubmitMark.Refused;
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            var why = $"MIM returned job {jobIds[0]}, which another transfer already tracks. Not resubmitted; verify in MIM.";
            if (await _repo.FailConflictingTransferThenAuditAsync(t.JobId, t.TransferId, t.ClaimToken, why, ct))
                _log.LogError("Job {JobId}: transfer {TransferId}: {Why}", t.JobId, t.TransferId, why);
            else
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the conflict on MIM job {MimJobId} was not recorded on it.",
                    t.JobId, t.TransferId, jobIds[0]);
            return SubmitMark.Conflict;
        }
    }

    private static bool IsTransient(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || ex is MimApiException || (ex is TaskCanceledException && !ct.IsCancellationRequested);

    // 1 ----------------------------------------------------------------------------------------
    /// <summary>
    /// Pass 1: cancels the pending work of every VALIDATED or RUNNING job with a cancel request. The job's PENDING transfers
    /// and its PENDING and COPYING requests become CANCELLED, the job becomes CANCELLED and JOB_CANCELLED is audited, all in
    /// one transaction, so a failure part-way leaves the job active with its cancel request for the next tick. A job that is
    /// no longer VALIDATED or RUNNING when the change is written (another writer ended it after this pass read it) is left
    /// as it is. An unexpected error on one job is logged and the loop moves to the next.
    /// </summary>
    /// <param name="ct">Cancels the database calls.</param>
    internal async Task ApplyCancellationsAsync(CancellationToken ct)
    {
        foreach (var job in await _repo.GetJobsByStatusAsync(new[] { JobStatus.Validated, JobStatus.Running }, ct))
        {
            if (!job.CancelRequested) continue;
            await IsolateAsync($"Cancelling job {job.JobId}", async () =>
            {
                if (await _repo.CancelJobWorkAsync(job.JobId, ct))
                    _log.LogWarning("Job {JobId} cancelled.", job.JobId);
                else
                    _log.LogWarning("Job {JobId} was no longer active when its cancellation was applied; nothing was changed.", job.JobId);
            }, ct);
        }
    }

    // 2 ----------------------------------------------------------------------------------------
    /// <summary>
    /// Pass 2: reads the MIM job history of every SUBMITTED transfer (all its job IDs). All FINISHED: a retrieval stores its
    /// series and finishes; a copy finishes when MIM lists every requested series, finishes with a warning when it lists
    /// only some, and FAILS when it lists none (see FinishCopyAsync). Some failed in MIM (FAILED, CANT_RETRY,
    /// REJECTED, CANCELLED) and the rest FINISHED: FAILED. Still unfinished after RetrievalStallMinutes or CopyStallMinutes:
    /// FAILED, with a note to verify in MIM. A job history MIM no longer has also FAILS, but only once past the stall limit.
    /// Otherwise only the checked time is updated. A FAILED status that carries an audit event (TRANSFER_FAILED,
    /// TRANSFER_STALLED) is written with that event in one transaction, so a failure part-way leaves the transfer SUBMITTED.
    /// Each FINISHED or FAILED mark applies only under the claim the pass read; a refused one (another writer settled or
    /// claimed the row) leaves the row and the audit trail unchanged and logs a warning. A retrieval's series are stored in
    /// the same transaction as its mark, so a refused mark stores none.
    /// A transient MIM or network error leaves the transfer for the next tick; an unexpected error on one transfer is
    /// logged and the loop moves to the next.
    /// </summary>
    /// <param name="ct">Cancels the database and MIM calls.</param>
    internal async Task PollSubmittedAsync(CancellationToken ct)
    {
        foreach (var t in await _repo.GetTransfersByStatusAsync(TransferStatus.Submitted, ct))
            await IsolateAsync($"Polling transfer {t.TransferId}", () => PollOneAsync(t, ct), ct);
    }

    private async Task PollOneAsync(TransferRecord t, CancellationToken ct)
    {
        var ids = new List<string> { t.MimJobId! };
        if (!string.IsNullOrEmpty(t.AdditionalMimJobIds))
            ids.AddRange(t.AdditionalMimJobIds.Split(',', StringSplitOptions.RemoveEmptyEntries));

        var histories = new List<MimJobHistory>();
        bool missing = false;
        try
        {
            foreach (var id in ids)
            {
                var h = await _mim.GetJobHistoryAsync(id, ct);
                if (h is null) missing = true; else histories.Add(h);
            }
        }
        catch (Exception ex) when (IsTransient(ex, ct))
        {
            _log.LogWarning(ex, "Could not poll transfer {TransferId}; will retry.", t.TransferId);
            return;
        }

        var age = DateTimeOffset.Now - (t.SubmittedAt ?? DateTimeOffset.Now);
        var stall = TimeSpan.FromMinutes(t.Kind == "RETRIEVE" ? _opt.RetrievalStallMinutes : _opt.CopyStallMinutes);
        var statuses = histories.Select(h => (h.Status ?? "").ToUpperInvariant()).ToList();

        if (missing)
        {
            if (age > stall && !await _repo.MarkTerminalAsync(t.TransferId, t.ClaimToken, TransferStatus.Failed, null, null, "MIM job history not found.", ct))
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FAILED mark for its missing MIM job history was not recorded on it.",
                    t.JobId, t.TransferId);
            return;
        }

        if (statuses.All(s => s == "FINISHED"))
        {
            var series = histories.Where(h => h.Series is not null).SelectMany(h => h.Series!).ToList();
            if (t.Kind == "RETRIEVE")
            {
                // The mark and the series are written in one transaction (issue #43).
                if (!await _repo.FinishRetrievalAsync(t.TransferId, t.ClaimToken, series.Count,
                        series.Select(ToSeriesRecord).Where(s => s.SeriesInstanceUid.Length > 0), ct))
                    _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FINISHED mark and the series MIM listed were not recorded on it.",
                        t.JobId, t.TransferId);
            }
            else
            {
                await FinishCopyAsync(t, series, ct);
            }
            return;
        }

        if (statuses.Any(s => MimFailed.Contains(s)) && statuses.All(s => s == "FINISHED" || MimFailed.Contains(s)))
        {
            var reason = string.Join(" | ", histories.Where(h => MimFailed.Contains(h.Status ?? ""))
                .Select(h => $"{h.Status}: {h.FailureReason}"));
            if (!await _repo.FailTransferWithAuditAsync(t.JobId, t.TransferId, t.ClaimToken, string.Join(",", statuses.Distinct()),
                    histories.Sum(h => h.Series?.Count ?? 0), reason, ct))
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FAILED mark for a MIM job that failed was not recorded on it.",
                    t.JobId, t.TransferId);
            return;
        }

        if (age > stall)
        {
            var reason = $"Still {string.Join(",", statuses.Distinct())} after {(int)age.TotalMinutes} min. " +
                         "The MIM job may still be running; verify in MIM before resubmitting.";
            if (!await _repo.FailStalledTransferWithAuditAsync(t.JobId, t.TransferId, t.ClaimToken, string.Join(",", statuses.Distinct()), reason, ct))
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FAILED mark for a MIM job past the stall limit was not recorded on it.",
                    t.JobId, t.TransferId);
        }
        else
        {
            await _repo.MarkCheckedAsync(t.TransferId, string.Join(",", statuses.Distinct()), ct);
        }
    }

    /// <summary>
    /// Settles a COPY whose MIM jobs all FINISHED by comparing the distinct series UIDs the job histories list with the
    /// series the transfer was meant to move. MIM lists only the series that "triggered the job", so a short list does not
    /// prove a series is missing, and the destination cannot be queried through the API. Every requested series listed:
    /// FINISHED. Some listed: FINISHED with a warning (counts and modalities only, never UIDs), a COPY_SERIES_UNLISTED audit
    /// event, and a warning appended to the message of each request whose own series were unlisted, all in one transaction
    /// (a failure part-way leaves the transfer SUBMITTED for the next poll). None listed: FAILED with a TRANSFER_FAILED
    /// audit event, also in one transaction. Stored series short of ExpectedSeriesCount count as unlisted with an unknown modality.
    /// A transfer without stored series falls back to comparing the count with ExpectedSeriesCount. A FINISHED or FAILED
    /// mark refused because the row no longer holds the claim logs a warning; a refused warned copy writes nothing and also logs one.
    /// </summary>
    private async Task FinishCopyAsync(TransferRecord t, List<Dictionary<string, JsonElement>> series, CancellationToken ct)
    {
        var rows = await _repo.GetCopySeriesAsync(t.TransferId, ct);
        if (rows.Count == 0)
        {
            var want = t.ExpectedSeriesCount ?? 0;
            if (series.Count < want)
            {
                if (!await _repo.MarkTerminalAsync(t.TransferId, t.ClaimToken, TransferStatus.Failed, "FINISHED", series.Count,
                        $"MIM finished but matched only {series.Count} of {want} series in the staging list.", ct))
                    _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FAILED mark for a job history that lists fewer series than expected was not recorded on it.",
                        t.JobId, t.TransferId);
            }
            else if (!await _repo.MarkTerminalAsync(t.TransferId, t.ClaimToken, TransferStatus.Finished, "FINISHED", series.Count, null, ct))
            {
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FINISHED mark for a job history that lists the expected number of series was not recorded on it.",
                    t.JobId, t.TransferId);
            }
            return;
        }

        var listed = series.Select(s => SeriesFields.Get(s, "SeriesInstanceUID"))
            .Where(u => !string.IsNullOrEmpty(u)).ToHashSet(StringComparer.Ordinal);
        // One modality per distinct UID (the same series can be stored for several requests).
        var expected = rows.GroupBy(r => r.SeriesInstanceUid, StringComparer.Ordinal)
            .Select(g => (Uid: g.Key, Modality: g.Select(r => r.Modality).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))))
            .ToList();
        var total = Math.Max(expected.Count, t.ExpectedSeriesCount ?? 0);
        var found = expected.Count(e => listed.Contains(e.Uid));
        var unlistedModalities = expected.Where(e => !listed.Contains(e.Uid)).Select(e => e.Modality)
            .Concat(Enumerable.Repeat<string?>(null, total - expected.Count)).ToList();

        if (unlistedModalities.Count == 0)
        {
            if (!await _repo.MarkTerminalAsync(t.TransferId, t.ClaimToken, TransferStatus.Finished, "FINISHED", found, null, ct))
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FINISHED mark for a job history that lists every requested series was not recorded on it.",
                    t.JobId, t.TransferId);
        }
        else if (found == 0)
        {
            // The FAILED mark and its TRANSFER_FAILED audit event are written in one transaction (issue #25).
            var reason = $"MIM finished but its job history lists none of the {total} series requested.";
            if (!await _repo.FailTransferWithAuditAsync(t.JobId, t.TransferId, t.ClaimToken, "FINISHED", 0, reason, ct))
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FAILED mark for a job history that lists none of the requested series was not recorded on it.",
                    t.JobId, t.TransferId);
        }
        else
        {
            var warning = RequestMessage.UnlistedWarning(found, total, unlistedModalities);

            // Each request hears only about its own series; series with no stored row go to the request that created the copy.
            var requestWarnings = new List<(long RequestPk, string Text)>();
            foreach (var r in rows.GroupBy(r => r.RequestPk))
            {
                var mine = r.GroupBy(x => x.SeriesInstanceUid, StringComparer.Ordinal).Select(g => g.First()).ToList();
                var missing = mine.Where(x => !listed.Contains(x.SeriesInstanceUid)).Select(x => x.Modality).ToList();
                var mineTotal = mine.Count;
                if (r.Key == t.RequestPk && total > expected.Count)
                {
                    missing.AddRange(Enumerable.Repeat<string?>(null, total - expected.Count));
                    mineTotal += total - expected.Count;
                }
                if (missing.Count > 0)
                    requestWarnings.Add((r.Key, RequestMessage.UnlistedWarning(mineTotal - missing.Count, mineTotal, missing)));
            }

            // A FINISHED COPY with a FailureReason is a warned copy: CloseJobsAsync counts these (Repository.CountWarnedCopiesForJobAsync)
            // to close the job COMPLETED_WITH_ISSUES, so this reason is the job-status signal. No other FINISHED call stores a reason.
            // The mark, the audit event and the request warnings are written in one transaction (issue #14).
            if (await _repo.FinishWarnedCopyAsync(t.JobId, t.TransferId, t.ClaimToken, found, warning, requestWarnings, ct))
                _log.LogWarning("Job {JobId}: copy transfer {TransferId} finished; {Warning}", t.JobId, t.TransferId, warning);
            else
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FINISHED mark for a job history that lists only some of the requested series was not recorded on it.",
                    t.JobId, t.TransferId);
        }
    }

    private static SeriesRecord ToSeriesRecord(Dictionary<string, JsonElement> d)
    {
        string? G(string k) => SeriesFields.Get(d, k);
        var studyDateTime = G("StudyDateTime");
        return new SeriesRecord
        {
            SeriesInstanceUid = MimAssistantClient.Truncate(G("SeriesInstanceUID"), 128),
            StudyInstanceUid = NullIfEmpty(MimAssistantClient.Truncate(G("StudyInstanceUID"), 128)),
            StudyDate = MimTime.DatePart(studyDateTime) ?? ParseDicomDate(G("StudyDate")),
            StudyDateTime = NullIfEmpty(MimAssistantClient.Truncate(studyDateTime, 40)),
            Modality = NullIfEmpty(MimAssistantClient.Truncate(G("Modality"), 16)),
            StudyDescription = NullIfEmpty(MimAssistantClient.Truncate(G("StudyDescription"), 256)),
            SeriesDescription = NullIfEmpty(MimAssistantClient.Truncate(G("SeriesDescription"), 256)),
            PatientId = NullIfEmpty(MimAssistantClient.Truncate(G("PatientID"), 64)),
        };
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static DateTime? ParseDicomDate(string? s) =>
        s is { Length: 8 } && DateTime.TryParseExact(s, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    // 3 ----------------------------------------------------------------------------------------
    /// <summary>
    /// Pass 3: settles UNKNOWN transfers (sent, outcome uncertain). Queries MIM's recent activity once for all statuses,
    /// starting 2 minutes before the oldest submission, keeping jobs whose rule name starts with "MIM Assistant API Rule
    /// Transfer". For each transfer: adopt matching MIM job(s) (SUBMITTED, audited RECONCILED); otherwise do nothing until the
    /// transfer is older than ReconcileGraceMinutes; then, if a possible match exists (possible &gt; 0), hold and FAIL only after the
    /// stall limit; if nothing fits, requeue for resubmission while Attempts is below MaxSubmitAttempts, else FAIL.
    /// An adoption, a FAIL or a requeue here is written with its audit event (RECONCILED, TRANSFER_FAILED, RESUBMIT) in one
    /// transaction, so a failure part-way leaves the transfer UNKNOWN. Each applies only under the claim the pass read; a
    /// refused one (another writer settled or claimed the row) writes nothing and logs a warning naming what was not
    /// recorded. If MIM cannot be queried the whole pass is deferred.
    /// </summary>
    /// <param name="ct">Cancels the database and MIM calls.</param>
    internal async Task ReconcileUnknownAsync(CancellationToken ct)
    {
        var unknown = await _repo.GetTransfersByStatusAsync(TransferStatus.Unknown, ct);
        if (unknown.Count == 0) return;

        var since = unknown.Min(t => t.SubmittedAt ?? DateTimeOffset.Now).AddMinutes(-2);
        var recent = new Dictionary<string, MimJobHistory>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var status in AllMimStatuses)
                foreach (var h in await _mim.GetRecentActivityAsync(status, since, ct))
                    if (h.JobId is not null && (h.RuleName ?? "").StartsWith(ApiRulePrefix, StringComparison.OrdinalIgnoreCase))
                        recent.TryAdd(h.JobId, h);
        }
        catch (Exception ex) when (IsTransient(ex, ct))
        {
            _log.LogWarning(ex, "Could not query recent activity; reconciliation deferred.");
            return;
        }

        foreach (var t in unknown)
            await IsolateAsync($"Reconciling transfer {t.TransferId}", () => ReconcileOneAsync(t, recent, unknown, ct), ct);
    }

    private async Task ReconcileOneAsync(TransferRecord t, Dictionary<string, MimJobHistory> recent, IReadOnlyList<TransferRecord> unknown, CancellationToken ct)
    {
        var (matches, possible) = await FindMatchingMimJobsAsync(t, recent.Values, unknown, ct);
        if (matches.Count > 0)
        {
            var ids = matches.Select(m => m.JobId!).ToList();
            foreach (var id in ids) recent.Remove(id);
            await MarkSubmittedOrFlagConflictAsync(t, ids, $"Adopted MIM job(s) {string.Join(", ", ids)} after an uncertain submission.", ct);
            return;
        }

        var age = DateTimeOffset.Now - (t.SubmittedAt ?? DateTimeOffset.Now);
        if (age < TimeSpan.FromMinutes(_opt.ReconcileGraceMinutes)) return;

        if (possible > 0)
        {
            // A MIM job that could be ours exists but cannot be attributed yet (no series listed, or several
            // UNKNOWN transfers fit it). Resubmitting could duplicate it, so wait; give up to manual review
            // after the stall limit.
            var stall = TimeSpan.FromMinutes(t.Kind == "RETRIEVE" ? _opt.RetrievalStallMinutes : _opt.CopyStallMinutes);
            if (age > stall)
            {
                var why = $"{possible} unattributed MIM job(s) could belong to this transfer; not resubmitted. Verify in MIM.";
                if (!await _repo.FailTransferWithAuditAsync(t.JobId, t.TransferId, t.ClaimToken, null, null, why, ct))
                    _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FAILED mark for a transfer held for unattributed MIM jobs was not recorded on it.",
                        t.JobId, t.TransferId);
            }
            return;
        }

        if (t.Attempts < _opt.MaxSubmitAttempts)
        {
            if (!await _repo.RequeueWithAuditAsync(t.JobId, t.TransferId, t.ClaimToken, DateTimeOffset.Now,
                    "No MIM job found after an uncertain submission; resubmitting.",
                    $"Attempt {t.Attempts} produced no MIM job within {_opt.ReconcileGraceMinutes} min.", ct))
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer UNKNOWN under this claim; the resubmission after no MIM job was found was not scheduled.",
                    t.JobId, t.TransferId);
        }
        else
        {
            var reason = $"Submission outcome unknown after {t.Attempts} attempts; no matching MIM job found. Check the MIM Assistant service log.";
            if (!await _repo.FailTransferWithAuditAsync(t.JobId, t.TransferId, t.ClaimToken, null, null, reason, ct))
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; the FAILED mark for a transfer out of submit attempts was not recorded on it.",
                    t.JobId, t.TransferId);
        }
    }

    /// <summary>
    /// Returns the MIM jobs that are provably this transfer's: every listed series fits the transfer
    /// (retrieve: patient, source AE, modality and study date inside the window; copy: UIDs are a subset of
    /// the expected UIDs), and no other UNKNOWN transfer fits the same job. One submission can produce several
    /// MIM jobs, so all of them are returned; if any fitting job is contested, none are. <c>possible</c> counts
    /// jobs that might be ours but cannot be attributed yet (still active with no series listed). A finished or
    /// failed job with no series is not counted: it moved nothing, so it must not block a resubmission.
    /// </summary>
    private async Task<(List<MimJobHistory> Matches, int Possible)> FindMatchingMimJobsAsync(
        TransferRecord t, IEnumerable<MimJobHistory> candidates, IReadOnlyList<TransferRecord> allUnknown, CancellationToken ct)
    {
        var job = await JobAsync(t.JobId, ct);
        if (job is null) return (new List<MimJobHistory>(), 0);
        var earliest = (t.SubmittedAt ?? DateTimeOffset.Now).AddMinutes(-5); // tolerate SQL/MIM clock skew

        var expected = new Dictionary<long, HashSet<string>>();
        async Task<HashSet<string>> ExpectedAsync(TransferRecord x)
        {
            if (!expected.TryGetValue(x.TransferId, out var set))
                expected[x.TransferId] = set = (await _repo.GetCopySeriesAsync(x.TransferId, ct))
                    .Select(r => r.SeriesInstanceUid).ToHashSet(StringComparer.Ordinal);
            return set;
        }

        async Task<bool?> FitsAsync(TransferRecord x, MimJobHistory h)   // true = fits, false = no, null = undecidable
        {
            var series = h.Series ?? new();
            if (x.Kind == "RETRIEVE")
            {
                if (!string.Equals(h.PatientId?.Trim(), x.Mrn, StringComparison.OrdinalIgnoreCase)) return false;
                var xJob = await JobAsync(x.JobId, ct);
                var sourceAe = xJob is null ? null : JsonSerializer.Deserialize<DataLocation>(xJob.SourceLocationJson, MimJson.Options)?.AeTitle;
                if (sourceAe is null || !string.Equals(h.SourceIdentifier?.AeTitle, sourceAe, StringComparison.OrdinalIgnoreCase)) return false;
                if (series.Count == 0) return null;
                return series.All(s =>
                {
                    var d = MimTime.DatePart(SeriesFields.Get(s, "StudyDateTime"));
                    return d is not null && d >= x.WindowStart && d <= x.WindowEnd &&
                           string.Equals(SeriesFields.Get(s, "Modality"), x.Modality, StringComparison.OrdinalIgnoreCase);
                });
            }
            var exp = await ExpectedAsync(x);
            if (exp.Count == 0) return false;
            if (series.Count == 0) return null;
            var uids = series.Select(s => SeriesFields.Get(s, "SeriesInstanceUID")).Where(u => u is not null).ToList();
            return uids.Count > 0 && uids.All(u => exp.Contains(u!));
        }

        var fits = new List<MimJobHistory>();
        int possible = 0;
        foreach (var h in candidates)
        {
            if (!MimTime.TryParse(h.ReceivedTime, out var received) || received < earliest) continue;
            if (await _repo.IsMimJobIdKnownAsync(h.JobId!, ct)) continue;
            var f = await FitsAsync(t, h);
            if (f == true) fits.Add(h);
            else if (f is null && !IsTerminalMimStatus(h.Status)) possible++;
        }

        if (fits.Count == 0) return (fits, possible);

        // Refuse if another UNKNOWN transfer of the same kind would also accept any of these jobs (e.g. adjacent windows).
        foreach (var fit in fits)
            foreach (var other in allUnknown)
                if (other.TransferId != t.TransferId && other.Kind == t.Kind && await FitsAsync(other, fit) == true)
                    return (new List<MimJobHistory>(), possible + fits.Count);

        return (fits, 0);
    }

    private static bool IsTerminalMimStatus(string? status) =>
        string.Equals(status, "FINISHED", StringComparison.OrdinalIgnoreCase) || MimFailed.Contains(status ?? "");

    // 4 & 6 ------------------------------------------------------------------------------------
    /// <summary>
    /// Passes 4 and 6: submits due PENDING transfers of one kind in job then transfer order (at most 200 are read per pass), while free slots
    /// remain (<paramref name="globalLimit"/> minus transfers already active). Retrievals also respect each job's --max-concurrent.
    /// Before each POST the engine lock is re-checked and the transfer is claimed with a compare-and-swap; the first claim moves
    /// a VALIDATED job to RUNNING. Outcomes: Accepted, SUBMITTED (a job ID already tracked by another transfer FAILS it);
    /// NoSeries, a retrieval ends NO_SERIES, a copy is requeued after CopyNoSeriesRetryMinutes until MaxSubmitAttempts and then
    /// FAILED; Rejected, FAILED; Uncertain, left UNKNOWN for reconciliation; NotSent (token or throttling problem), the transfer
    /// is put back without using an attempt and both submit passes pause for 5 minutes. Does nothing while paused.
    /// The FAILED mark of a rejection or of a job ID conflict commits before its audit event (TRANSFER_REJECTED,
    /// MIM_JOB_ID_CONFLICT) and is never rolled back: MIM has answered, and a transfer left UNKNOWN could be submitted again.
    /// The updates after the POST are guarded by the claim. When MIM accepted, rejected or answered NO_SERIES, or the POST
    /// was not sent, and the update is refused (the row passed to another claim), nothing changes and a warning names the
    /// MIM job ID or error code. A refused revert after NotSent still pauses submissions.
    /// </summary>
    /// <param name="kind">The transfer kind to submit: "RETRIEVE" (VNA to staging) or "COPY" (staging list to destination).</param>
    /// <param name="globalLimit">Most transfers of this kind allowed to be active at once (MaxConcurrentRetrievals or MaxConcurrentCopies).</param>
    /// <param name="ct">Cancels the database calls. The POST to MIM is deliberately not cancelled by shutdown (an interrupted POST would leave its outcome unknown); the HTTP timeout still bounds it.</param>
    internal async Task SubmitPendingAsync(string kind, int globalLimit, CancellationToken ct)
    {
        if (DateTimeOffset.Now < _submitPausedUntil) return;
        int slots = globalLimit - await _repo.CountActiveTransfersAsync(kind, ct);
        if (slots <= 0) return;

        var perJob = await _repo.CountActiveTransfersByJobAsync(kind, ct);
        foreach (var t in await _repo.GetDuePendingTransfersAsync(kind, 200, ct))
        {
            if (slots <= 0) break;
            var job = await JobAsync(t.JobId, ct);
            if (job is null) continue;

            int jobActive = perJob.TryGetValue(t.JobId, out var n) ? n : 0;
            if (kind == "RETRIEVE" && job.MaxConcurrent is int mc && jobActive >= mc) continue;

            // The lock is checked at the start of each tick, but a pass can run for minutes. Re-check it before every
            // POST so an instance that lost its lock session mid-pass stops submitting at once.
            if (!await _guard.EnsureHeldAsync(ct))
            {
                _log.LogWarning("Engine lock lost during the {Kind} submit pass; stopping the pass.", kind);
                return;
            }

            // Compare-and-swap claim: if another instance (or a cancel) got here first, do not POST.
            var claim = await _repo.BeginSubmitAsync(t.TransferId, ct);
            if (claim is null)
            {
                _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer PENDING when claimed; skipped.", t.JobId, t.TransferId);
                continue;
            }
            t.ClaimToken = claim;
            if (job.Status == JobStatus.Validated)
            {
                await _repo.SetJobRunningAsync(job.JobId, ct);
                job.Status = JobStatus.Running;
            }

            // Not cancelled by service shutdown: an interrupted POST leaves MIM's outcome unknown (and the row in
            // reconciliation). The HTTP timeout still bounds it; the host shutdown timeout allows for it.
            var result = await _mim.TransferAsync(t.PayloadJson, CancellationToken.None);
            int attempt = t.Attempts + 1;

            if (result.Outcome == TransferOutcome.NotSent)
            {
                // Circuit breaker: an auth/token/throttling problem affects every transfer. Put this one back without
                // consuming an attempt and pause both submit passes.
                _submitPausedUntil = DateTimeOffset.Now + SubmitPause;
                if (!await _repo.RevertSubmitAsync(t.TransferId, t.ClaimToken, _submitPausedUntil, $"{result.ErrorCode}: {result.Message}", ct))
                    _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer UNKNOWN under this claim; the return to PENDING after a submission that was not sent ({Code}) was not recorded on it.",
                        t.JobId, t.TransferId, result.ErrorCode);
                _log.LogError("MIM submissions paused: {Code} {Message}. For token errors, check the MIM Assistant token (protect-token).",
                    result.ErrorCode, result.Message);
                return;
            }

            switch (result.Outcome)
            {
                case TransferOutcome.Accepted:
                    var mark = await MarkSubmittedOrFlagConflictAsync(t, result.JobIds, null, ct);
                    if (mark == SubmitMark.Conflict) break;
                    // A refused mark still takes a slot: MIM accepted a job for this transfer, whichever claim now holds the row.
                    slots--;
                    perJob[t.JobId] = jobActive + 1;
                    if (mark == SubmitMark.Marked)
                        _log.LogInformation("Job {JobId}: {Kind} transfer {TransferId} accepted as MIM job {MimJobId}.",
                            t.JobId, kind, t.TransferId, result.JobIds[0]);
                    break;

                case TransferOutcome.NoSeries when kind == "RETRIEVE":
                    if (!await _repo.MarkTerminalAsync(t.TransferId, t.ClaimToken, TransferStatus.NoSeries, null, 0, result.Message, ct))
                        _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; MIM's answer ({Code}) was not recorded on it.",
                            t.JobId, t.TransferId, result.ErrorCode);
                    break;

                case TransferOutcome.NoSeries:
                    // The staging list may still be indexing series that just arrived from the VNA.
                    if (attempt < _opt.MaxSubmitAttempts)
                    {
                        if (!await _repo.RequeueAsync(t.TransferId, t.ClaimToken, DateTimeOffset.Now.AddMinutes(_opt.CopyNoSeriesRetryMinutes),
                                "Series not yet found in the staging list; retrying.", ct))
                            _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer UNKNOWN under this claim; the retry after MIM's answer ({Code}) was not scheduled.",
                                t.JobId, t.TransferId, result.ErrorCode);
                    }
                    else if (!await _repo.MarkTerminalAsync(t.TransferId, t.ClaimToken, TransferStatus.Failed, null, 0,
                                 "Selected series were not found in the staging list.", ct))
                        _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; MIM's answer ({Code}) on its last attempt was not recorded on it.",
                            t.JobId, t.TransferId, result.ErrorCode);
                    break;

                case TransferOutcome.Rejected:
                    // MIM has answered, so the FAILED mark commits first and the audit event follows it (never one transaction).
                    if (!await _repo.FailRejectedTransferThenAuditAsync(t.JobId, t.TransferId, t.ClaimToken, $"{result.ErrorCode}: {result.Message}", ct))
                        _log.LogWarning("Job {JobId}: transfer {TransferId} was no longer in flight under this claim; MIM's rejection ({Code}) was not recorded on it.",
                            t.JobId, t.TransferId, result.ErrorCode);
                    break;

                default: // Uncertain: row stays UNKNOWN and is reconciled; never resent immediately.
                    slots--;
                    perJob[t.JobId] = jobActive + 1;
                    await _repo.AuditAsync(t.JobId, t.TransferId, "SUBMIT_UNCERTAIN", $"{result.ErrorCode}: {result.Message}", ct);
                    _log.LogWarning("Job {JobId}: transfer {TransferId} outcome uncertain ({Code}); will reconcile.",
                        t.JobId, t.TransferId, result.ErrorCode);
                    break;
            }
        }
    }

    // 5 ----------------------------------------------------------------------------------------
    /// <summary>
    /// Pass 5: decides every PENDING request whose retrievals have all ended. A failed retrieval makes the request FAILED and a
    /// cancelled one CANCELLED. Otherwise <see cref="SelectionEngine"/> chooses the series, and for a COPYING outcome the selected
    /// series that no live COPY transfer of the job already carries are queued, MaxSeriesPerCopyRequest per transfer. A series
    /// another request of the job already queued is not queued again: the request points at that transfer. The new transfers, the
    /// decisions and the request's status are saved in one transaction. Each request update applies only while the request is
    /// still PENDING; when it is not (another writer changed it after this pass read it), nothing is written and a warning is
    /// logged. An unexpected error on one request is logged and the loop moves to the next.
    /// </summary>
    /// <param name="ct">Cancels the database calls.</param>
    internal async Task RunSelectionAsync(CancellationToken ct)
    {
        foreach (var req in await _repo.GetRequestsReadyForSelectionAsync(ct))
            await IsolateAsync($"Selection for request {req.RequestPk}", () => SelectOneAsync(req, ct), ct);
    }

    private async Task SelectOneAsync(RequestRecord req, CancellationToken ct)
    {
        var job = await JobAsync(req.JobId, ct);
        if (job is null) return;

        var states = await _repo.GetRetrievalStatesForRequestAsync(req.RequestPk, ct);
        var failed = states.Where(s => s.Status == TransferStatus.Failed).ToList();
        if (failed.Count > 0)
        {
            if (!await _repo.SetRequestStatusAsync(req.RequestPk, RequestStatus.Pending, RequestStatus.Failed,
                    "VNA retrieval failed: " + string.Join(" | ", failed.Select(f => f.FailureReason)), ct))
                _log.LogWarning("Job {JobId} request {RequestId} was no longer PENDING; its FAILED mark after a failed retrieval was not recorded.",
                    req.JobId, req.RequestId);
            return;
        }
        if (states.Any(s => s.Status == TransferStatus.Cancelled))
        {
            if (!await _repo.SetRequestStatusAsync(req.RequestPk, RequestStatus.Pending, RequestStatus.Cancelled, "Retrieval cancelled.", ct))
                _log.LogWarning("Job {JobId} request {RequestId} was no longer PENDING; its CANCELLED mark after a cancelled retrieval was not recorded.",
                    req.JobId, req.RequestId);
            return;
        }

        var series = await _repo.GetSeriesForRequestAsync(req.RequestPk, ct);
        var outcome = SelectionEngine.Select(req, job, series);

        var newCopies = new List<NewCopy>();
        var queued = await _repo.GetQueuedCopyUidsAsync(req.JobId, ct);
        if (outcome.Status == RequestStatus.Copying)
        {
            var stagingList = JsonSerializer.Deserialize<DataLocation>(job.StagingListJson, MimJson.Options)!;
            var destination = JsonSerializer.Deserialize<DataLocation>(job.DestinationJson, MimJson.Options)!;
            var toCopy = outcome.Decisions.Where(d => d.Selected)
                .Select(d => d.Series.SeriesInstanceUid)
                .Where(u => !queued.ContainsKey(u))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            foreach (var chunk in toCopy.Chunk(Math.Max(1, _opt.MaxSeriesPerCopyRequest)))
            {
                var payload = FilterBuilder.ToJson(new TransferRequest
                {
                    SeriesToMove = new SeriesSearchParam
                    {
                        SeriesFilter = FilterBuilder.SeriesUids(chunk),
                        DataLocationIdentifier = stagingList
                    },
                    Destination = destination,
                    Type = job.FinalOperation
                });
                newCopies.Add(new NewCopy(chunk, payload));
            }
        }

        if (!await _repo.SaveSelectionAsync(req, outcome, newCopies, queued, ct))
            _log.LogWarning("Job {JobId} request {RequestId} was no longer PENDING; its selection ({Status}) was not recorded and no copy was queued.",
                req.JobId, req.RequestId, outcome.Status);
        else if (outcome.Status != RequestStatus.Copying)
            _log.LogInformation("Job {JobId} request {RequestId}: {Status}.", req.JobId, req.RequestId, outcome.Status);
    }

    // 7 ----------------------------------------------------------------------------------------
    /// <summary>
    /// Pass 7: closes every COPYING request whose copy transfers are all terminal. All FINISHED: COMPLETED, keeping the
    /// request message, which already holds any unlisted-series warnings (FinishCopyAsync). Otherwise FAILED with the
    /// failed copies' reasons, followed by the existing message. The update applies only while the request is still COPYING;
    /// when it is not, nothing is written and a warning is logged.
    /// </summary>
    /// <param name="ct">Cancels the database calls.</param>
    internal async Task CloseRequestsAsync(CancellationToken ct)
    {
        foreach (var req in await _repo.GetRequestsByStatusAsync(RequestStatus.Copying, ct))
            await IsolateAsync($"Closing request {req.RequestPk}", () => CloseRequestAsync(req, ct), ct);
    }

    private async Task CloseRequestAsync(RequestRecord req, CancellationToken ct)
    {
        var copies = await _repo.GetCopyStatesForRequestAsync(req.RequestPk, ct);
        if (copies.Any(c => !TransferStatus.Terminal.Contains(c.Status))) return;

        var bad = copies.Where(c => c.Status != TransferStatus.Finished).ToList();
        if (bad.Count == 0)
        {
            if (!await _repo.SetRequestStatusAsync(req.RequestPk, RequestStatus.Copying, RequestStatus.Completed, req.Message, ct))
                _log.LogWarning("Job {JobId} request {RequestId} was no longer COPYING; its COMPLETED mark was not recorded.",
                    req.JobId, req.RequestId);
        }
        else
        {
            // The failure leads; the existing message follows and its warnings from finished copies (FinishCopyAsync) stay visible,
            // folded into one summary when everything would pass the Message column's length.
            var lead = $"{bad.Count} of {copies.Count} copy transfers failed: " + string.Join(" | ",
                bad.Select(b => string.IsNullOrWhiteSpace(b.FailureReason) ? "no reason recorded" : b.FailureReason).Distinct());
            if (!await _repo.SetRequestStatusAsync(req.RequestPk, RequestStatus.Copying, RequestStatus.Failed,
                    RequestMessage.WithFailureLead(lead, req.Message, RequestMessage.MaxLength), ct))
                _log.LogWarning("Job {JobId} request {RequestId} was no longer COPYING; its FAILED mark after failed copies was not recorded.",
                    req.JobId, req.RequestId);
        }
    }

    // 8 ----------------------------------------------------------------------------------------
    /// <summary>
    /// Pass 8: closes every VALIDATED or RUNNING job whose requests are all terminal and which has no transfer in flight, then
    /// writes the result files of finished jobs. The job is COMPLETED_WITH_ISSUES when any request is FAILED or REVIEW_REQUIRED,
    /// or when any copy finished with an unlisted-series warning; the audit detail then ends with UNLISTED_COPIES=n.
    /// The final status and its audit event (JOB_ plus the status) are written in one transaction, so a failure part-way
    /// leaves the job active for the next tick. An unexpected error on one job is logged and the loop moves to the next.
    /// A job with a cancel request is not closed here: pass 1 of the next tick cancels it. The database applies the same
    /// rule when the close is written, so a cancel request that arrives after this pass read the job still wins, and a job
    /// that is no longer VALIDATED or RUNNING is left as it is.
    /// </summary>
    /// <param name="ct">Cancels the database calls.</param>
    internal async Task CloseJobsAsync(CancellationToken ct)
    {
        foreach (var job in await _repo.GetJobsByStatusAsync(new[] { JobStatus.Validated, JobStatus.Running }, ct))
            await IsolateAsync($"Closing job {job.JobId}", () => CloseJobAsync(job, ct), ct);

        foreach (var job in await _repo.GetJobsNeedingResultsAsync(ct))
            await IsolateAsync($"Writing results for job {job.JobId} (will retry)", () => _writer.WriteAsync(job, ct), ct);
    }

    private async Task CloseJobAsync(JobRecord job, CancellationToken ct)
    {
        // A job still waiting for its cancellation (requested mid-tick, or pass 1 failed) is left for pass 1 of the next tick.
        if (job.CancelRequested) return;
        if (await _repo.CountOpenRequestsAsync(job.JobId, ct) > 0) return;
        if (await _repo.CountActiveTransfersForJobAsync(job.JobId, ct) > 0) return;

        var counts = await _repo.GetRequestStatusCountsAsync(job.JobId, ct);
        var warnedCopies = await _repo.CountWarnedCopiesForJobAsync(job.JobId, ct);
        bool issues = counts.ContainsKey(RequestStatus.Failed) || counts.ContainsKey(RequestStatus.Review) || warnedCopies > 0;
        var status = issues ? JobStatus.CompletedWithIssues : JobStatus.Completed;
        var detail = string.Join(", ", counts.Select(kv => $"{kv.Key}={kv.Value}"));
        if (warnedCopies > 0) detail += (detail.Length > 0 ? ", " : "") + $"UNLISTED_COPIES={warnedCopies}";
        if (await _repo.CompleteJobAsync(job.JobId, status, "JOB_" + status, detail, ct))
            _log.LogInformation("Job {JobId} '{JobName}' {Status}.", job.JobId, job.JobName, status);
        else
            _log.LogWarning("Job {JobId} was no longer active, or got a cancel request, while it was being closed; it was not closed as {Status}.",
                job.JobId, status);
    }
}
