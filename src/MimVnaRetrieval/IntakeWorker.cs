using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval;

/// <summary>
/// Inbox -> Processing -> (validated job in SQL) | Rejected.
/// Every FilePollSeconds, while this instance holds the engine lock, two steps run. (1) Scan the Inbox for *JobFileExtension
/// files; a file is moved to Processing as "yyyyMMdd-HHmmss_{name}" only once its size and write time have stayed the same for
/// FileStableSeconds (any change restarts the wait; a locked file is retried next poll). (2) Ingest each file in Processing,
/// in name order, that no job row refers to yet: size check, SHA-256, UTF-8 decode, duplicate check by hash, parse and validate,
/// resolve locations through MIM Assistant, plan the VNA retrievals, then store the job, its requests, its transfers and the
/// audit events JOB_ACCEPTED (plus JOB_WARNING per warning) in one SQL transaction. An accepted file stays in Processing until its results are written,
/// then the result writer archives it. A rejected file leaves Processing at once (original to Archive, error report to Rejected).
/// A transient problem (SQL, I/O, timeout, MIM unreachable) leaves the file in Processing for the next cycle; any other
/// unexpected error rejects it with a generic message.
/// </summary>
public sealed class IntakeWorker : BackgroundService
{
    private readonly ServiceOptions _opt;
    private readonly Repository _repo;
    private readonly LocationResolver _resolver;
    private readonly SingleInstanceGuard _guard;
    private readonly ILogger<IntakeWorker> _log;
    private readonly RepeatedFailureLog _transientFailures = new();
    private readonly Dictionary<string, (long Size, DateTime Write, DateTime FirstSeen)> _seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates the intake worker. Nothing runs until the host starts it.</summary>
    /// <param name="opt">Service settings (folders, polling and limits); <c>Value</c> is read once.</param>
    /// <param name="repo">Database access for creating jobs and checking for duplicates.</param>
    /// <param name="resolver">Resolves the file's source, staging and destination names to MIM data locations.</param>
    /// <param name="guard">Single-instance lock; intake runs only while it is held.</param>
    /// <param name="log">Logger for intake events.</param>
    public IntakeWorker(IOptions<ServiceOptions> opt, Repository repo, LocationResolver resolver,
                        SingleInstanceGuard guard, ILogger<IntakeWorker> log)
    {
        _guard = guard;
        _opt = opt.Value;
        _repo = repo;
        _resolver = resolver;
        _log = log;
    }

    /// <summary>
    /// Checks that every data folder exists, then repeats the intake cycle every FilePollSeconds until the host stops. The cycle is
    /// skipped when this instance does not hold the engine lock; an exception in a cycle is logged and the loop carries on.
    /// </summary>
    /// <param name="ct">Host shutdown token; cancellation ends the loop quietly.</param>
    /// <exception cref="InvalidOperationException">One or more data folders are missing. The worker never creates them (a runtime-created folder would get the volume's default ACL), and the exception stops the host.</exception>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Fail fast rather than create folders: a runtime-created folder inherits the volume's default ACL and
        // would expose PHI. Throwing here stops the host (BackgroundServiceExceptionBehavior.StopHost).
        var missing = _opt.MissingDataFolders();
        if (missing.Count > 0)
            throw new InvalidOperationException(
                "Data folder(s) missing: " + string.Join(", ", missing) +
                ". Run deploy/install-service.ps1 (it creates them with restricted ACLs) or fix the Service:*Path settings.");

        _log.LogInformation("Intake watching {Inbox} for *{Ext}", _opt.InboxPath, _opt.JobFileExtension);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await _guard.EnsureHeldAsync(ct))
                {
                    ScanInbox(DateTime.UtcNow);
                    await IngestProcessingAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Intake cycle failed."); }

            try { await Task.Delay(TimeSpan.FromSeconds(_opt.FilePollSeconds), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// Step 1 of a cycle: moves each *JobFileExtension file in the Inbox to Processing, as "yyyyMMdd-HHmmss_{name}" (local time),
    /// once an earlier scan saw it with the same size and write time at least FileStableSeconds before <paramref name="now"/>.
    /// A file seen for the first time, or changed since the last scan, starts its wait at <paramref name="now"/>. A file that
    /// cannot be moved (locked, or no permission) stays in the Inbox and is tried again on the next scan. A file that has left
    /// the Inbox is forgotten, so a later file of the same name waits in full.
    /// </summary>
    /// <param name="now">The time of this scan, in UTC. The worker passes the current time; tests pass their own.</param>
    internal void ScanInbox(DateTime now)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in Directory.EnumerateFiles(_opt.InboxPath, "*" + _opt.JobFileExtension))
        {
            present.Add(path);
            var fi = new FileInfo(path);
            if (_seen.TryGetValue(path, out var prev) && prev.Size == fi.Length && prev.Write == fi.LastWriteTimeUtc)
            {
                if ((now - prev.FirstSeen).TotalSeconds < _opt.FileStableSeconds) continue;
                var target = Path.Combine(_opt.ProcessingPath, $"{DateTime.Now:yyyyMMdd-HHmmss}_{fi.Name}");
                try
                {
                    File.Move(path, target);
                    _seen.Remove(path);
                    _log.LogInformation("Accepted {File} for processing.", fi.Name);
                }
                catch (IOException ex) { _log.LogDebug(ex, "{File} is still locked.", fi.Name); }
                catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "No permission to move {File}; check the service account's access to Inbox.", fi.Name); }
            }
            else
            {
                _seen[path] = (fi.Length, fi.LastWriteTimeUtc, now);
            }
        }

        foreach (var gone in _seen.Keys.Where(k => !present.Contains(k)).ToList()) _seen.Remove(gone);
    }

    /// <summary>
    /// Step 2 of a cycle: ingests each *JobFileExtension file in Processing, in name order, that no job row refers to yet. A file
    /// either becomes a job (and stays in Processing), is rejected (original to Archive, report to Rejected), or is left in
    /// Processing for the next cycle after a transient problem. One file's failure never stops the files after it
    /// (<see cref="ProcessEachAsync"/>).
    /// </summary>
    /// <param name="ct">Service shutdown token.</param>
    /// <returns>A task that completes when every file has been handled.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    internal Task IngestProcessingAsync(CancellationToken ct)
    {
        var files = Directory.EnumerateFiles(_opt.ProcessingPath, "*" + _opt.JobFileExtension).OrderBy(p => p).ToList();
        _transientFailures.Retain(files);
        return ProcessEachAsync(
            files,
            async path =>
            {
                if (!await _repo.IsProcessingFileRegisteredAsync(path, ct)) await IngestAsync(path, ct);
                _transientFailures.Clear(path);
            },
            (path, ex) =>
            {
                // A SQL outage would otherwise log the same warning every poll: log the 1st, 2nd, 4th, 8th... failure.
                if (_transientFailures.RecordFailure(path, out var n))
                    _log.LogWarning(ex, "Could not ingest {File} (transient, {Count} consecutive failures); will retry next cycle.",
                        Path.GetFileName(path), n);
            },
            RejectAfterFailure,
            ct);
    }

    /// <summary>
    /// Runs <paramref name="ingestOne"/> for each file, isolating failures so one bad file never blocks the rest.
    /// Transient failures (SQL, I/O, timeouts) leave the file in place for the next cycle; anything else is
    /// permanent for that file. Cancellation of <paramref name="ct"/> (service shutdown) propagates.
    /// </summary>
    /// <param name="paths">Files to ingest, handled in the order given.</param>
    /// <param name="ingestOne">Ingests one file. May throw.</param>
    /// <param name="onTransient">Called with the file and the exception for a transient failure (SqlException, IOException, TimeoutException, HttpRequestException, UnauthorizedAccessException); the file stays for the next cycle.</param>
    /// <param name="onPermanent">Called with the file and the exception for any other failure; the caller is expected to reject the file.</param>
    /// <param name="ct">Service shutdown token; checked before each file.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled, whether before a file or during its ingest.</exception>
    public static async Task ProcessEachAsync(IEnumerable<string> paths, Func<string, Task> ingestOne,
                                              Action<string, Exception> onTransient, Action<string, Exception> onPermanent,
                                              CancellationToken ct)
    {
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await ingestOne(path);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (IsTransient(ex)) { onTransient(path, ex); }
            catch (Exception ex) { onPermanent(path, ex); }
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is SqlException or IOException or TimeoutException or HttpRequestException or UnauthorizedAccessException;

    private void RejectAfterFailure(string path, Exception ex)
    {
        _log.LogError(ex, "Ingesting {File} failed; rejecting it.", Path.GetFileName(path));
        try
        {
            // Exception text is deliberately not copied into the submitter-visible errors file.
            Reject(path, new[] { $"Internal error while processing this file ({ex.GetType().Name}). Contact the service administrator; details are in the service event log." });
        }
        catch (Exception rejectEx) when (rejectEx is IOException or UnauthorizedAccessException)
        {
            _log.LogError(rejectEx, "Could not move {File} to Rejected; it will be retried next cycle.", Path.GetFileName(path));
        }
    }

    private async Task IngestAsync(string path, CancellationToken ct)
    {
        var fileName = Path.GetFileName(path);
        if (new FileInfo(path).Length > JobFileParser.MaxFileBytes)
        {
            Reject(path, new[] { $"The file is larger than {JobFileParser.MaxFileBytes / (1024 * 1024)} MB." });
            return;
        }
        var bytes = await File.ReadAllBytesAsync(path, ct);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var text = JobFileParser.Decode(bytes, out var decodeError);
        if (text is null)
        {
            Reject(path, new[] { decodeError! });
            return;
        }

        var existing = await _repo.FindJobByHashAsync(sha, ct);
        if (existing is not null)
        {
            Reject(path, new[] { $"An identical file was already submitted as job {existing}. Change the file (e.g. --job-name) to run it again." });
            return;
        }

        var parse = JobFileParser.Parse(text, _opt);
        if (!parse.IsValid)
        {
            Reject(path, parse.Errors.Concat(parse.Warnings.Select(w => "Warning: " + w)));
            return;
        }
        var job = parse.Job!;

        ResolvedLocations loc;
        try
        {
            loc = await _resolver.ResolveAsync(job, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or MimApiException or FileNotFoundException
                                       or System.Security.Cryptography.CryptographicException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            _log.LogWarning(ex, "Could not reach MIM Assistant to resolve locations for {File}; will retry.", fileName);
            return; // leave in Processing, retried next cycle
        }

        if (loc.Errors.Count > 0)
        {
            Reject(path, loc.Errors);
            return;
        }

        var plan = WindowPlanner.Plan(job, _opt.MaxMergedWindowDays);
        var retrievals = plan.Select(p => new NewRetrieval(
            p.Mrn, p.Modality, p.Start, p.End,
            FilterBuilder.ToJson(new TransferRequest
            {
                SeriesToMove = new SeriesSearchParam
                {
                    SeriesFilter = FilterBuilder.Retrieval(p.Mrn, p.Modality, p.Start, p.End),
                    DataLocationIdentifier = loc.Source!
                },
                Destination = loc.Staging!,
                Type = "COPY"
            }),
            p.RequestIds)).ToList();

        string J(DataLocation? d) => JsonSerializer.Serialize(d, MimJson.Options);

        var newJob = new NewJob
        {
            JobName = job.JobName,
            Owner = job.Owner,
            Description = job.Description,
            Protocol = job.Protocol,
            SourceFileName = fileName,
            ProcessingFilePath = path,
            SourceFileSha256 = sha,
            SourceName = job.Source,
            SourceLocationJson = J(loc.Source),
            StagingName = job.StagingAe,
            StagingLocationJson = J(loc.Staging),
            StagingListName = job.StagingList,
            StagingListJson = J(loc.StagingList),
            DestinationName = job.Destination,
            DestinationJson = J(loc.CopyDestination),
            FinalOperation = job.FinalOperation,
            WindowDays = job.WindowDays,
            Modalities = string.Join(",", job.Modalities),
            ExcludeSeries = job.ExcludeSeries.Count > 0 ? string.Join(";", job.ExcludeSeries) : null,
            SelectionRule = job.SelectionRule,
            MaxConcurrent = job.MaxConcurrent,
            RequestCount = job.Rows.Count
        };

        // CreateJobAsync also writes JOB_ACCEPTED and one JOB_WARNING per warning, in the same transaction as the job (issue #8).
        var jobId = await _repo.CreateJobAsync(newJob, job.Rows, job.WindowDays, retrievals, parse.Warnings, ct);

        _log.LogInformation("Job {JobId} '{JobName}' accepted: {Rows} requests, {Retrievals} retrievals -> {Destination}.",
            jobId, job.JobName, job.Rows.Count, retrievals.Count, job.Destination);
    }

    private void Reject(string path, IEnumerable<string> reasons)
    {
        var report = RejectFile(path, _opt, reasons);
        _log.LogWarning("Rejected {File}; see {Errors}.", Path.GetFileName(path), Path.GetFileName(report));
    }

    /// <summary>
    /// Moves a rejected job file into the service-only Archive and writes "{name}.errors.txt" into Rejected.
    /// Only the report goes to Rejected (readable by the whole submitter group): the original contains MRNs.
    /// The reasons must not contain row values that could be patient identifiers. Returns the report path.
    /// </summary>
    /// <param name="path">Full path of the rejected file in Processing; its name (with the timestamp prefix) names the report.</param>
    /// <param name="opt">Settings that give the RejectedPath and ArchivePath folders.</param>
    /// <param name="reasons">One line per reason, written to the report after a fixed header. Must not contain values that could identify a patient.</param>
    /// <returns>Full path of the report. It is "{name}.errors.txt", or "{yyyyMMdd-HHmmssfff}_{name}.errors.txt" if that file already exists.</returns>
    /// <exception cref="IOException">The original could not be archived (done first) or the report could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The service account lacks access to the Archive or Rejected folder.</exception>
    public static string RejectFile(string path, ServiceOptions opt, IEnumerable<string> reasons)
    {
        var name = Path.GetFileName(path);
        var report = Path.Combine(opt.RejectedPath, name + ".errors.txt");
        if (File.Exists(report)) report = Path.Combine(opt.RejectedPath, $"{DateTime.Now:yyyyMMdd-HHmmssfff}_{name}.errors.txt");

        JobFileArchive.Move(path, opt.ArchivePath, "rejected_");
        File.WriteAllLines(report,
            new[] { $"Rejected {DateTime.Now:yyyy-MM-dd HH:mm:ss}: {name}",
                    "The file has been removed from the service folders; fix your copy and drop it into the Inbox again.", "" }
                .Concat(reasons), new UTF8Encoding(false));
        return report;
    }
}
