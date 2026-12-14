using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// What an <see cref="IntakeWorker"/> test needs: the five data folders under a temporary root, settings that allow one
/// source, staging AE, staging list and destination, a fake MIM that lists those four locations, and a token file.
/// All names and identifiers are synthetic.
/// </summary>
internal sealed class IntakeHarness : IAsyncDisposable
{
    private readonly List<SingleInstanceGuard> _guards = new();

    public string Root { get; } = Directory.CreateTempSubdirectory("mvr-test-").FullName;
    public ServiceOptions Opt { get; }
    public FakeMim Mim { get; } = new();
    /// <summary>The log of every worker the harness builds.</summary>
    public CapturingLogger<IntakeWorker> Log { get; } = new();
    /// <summary>The log of the engine-lock guard of every worker the harness builds.</summary>
    public CapturingLogger<SingleInstanceGuard> GuardLog { get; } = new();
    /// <summary>Number of GET requests the fake MIM has answered through <see cref="MimAnswers"/>.</summary>
    public int MimCalls;

    public IntakeHarness()
    {
        Opt = new ServiceOptions
        {
            InboxPath = Folder("Inbox"), ProcessingPath = Folder("Processing"), CompletedPath = Folder("Completed"),
            RejectedPath = Folder("Rejected"), ArchivePath = Folder("Archive"),
            FileStableSeconds = 10,
            DefaultSource = "SRC", DefaultStagingAe = "STGAE", DefaultStagingList = "Staging",
            AllowedSources = { "SRC" }, AllowedStagingAes = { "STGAE" }, AllowedStagingLists = { "Staging" }, AllowedDestinations = { "DEST" },
        };
        TokenStore.Save(TokenFile, "synthetic-test-token-" + new string('x', 20));
        MimAnswers();
    }

    private string TokenFile => Path.Combine(Root, "token.bin");

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>Makes the fake MIM list the locations the settings allow; <paramref name="destination"/> names the one patient list it can send to.</summary>
    public void MimAnswers(string destination = "DEST")
    {
        Mim.Get["search-sources"] = () =>
        {
            Interlocked.Increment(ref MimCalls);
            return (HttpStatusCode.OK, @"[{""uniqueId"":""00000000-0000-0000-0000-000000000001"",""type"":""DCM"",""aeTitle"":""SRC""},
                {""uniqueId"":""00000000-0000-0000-0000-000000000002"",""type"":""RPL"",""patientListName"":""Staging""}]");
        };
        Mim.Get["send-to-destinations"] = () =>
        {
            Interlocked.Increment(ref MimCalls);
            return (HttpStatusCode.OK, @"[{""uniqueId"":""00000000-0000-0000-0000-000000000003"",""type"":""DCM"",""aeTitle"":""STGAE""},
                {""uniqueId"":""00000000-0000-0000-0000-000000000004"",""type"":""RPL"",""patientListName"":""" + destination + @"""}]");
        };
    }

    /// <summary>Builds a worker over the folders and the fake MIM. Its engine lock is released when the harness is disposed.</summary>
    public IntakeWorker Worker(string connectionString)
    {
        var config = Config(connectionString);
        var apiOpt = Options.Create(new MimApiOptions { TokenFile = TokenFile, BaseUrl = "https://mim.test/api/" });
        var client = new MimAssistantClient(Mim, new TokenProvider(apiOpt), apiOpt, NullLogger<MimAssistantClient>.Instance);
        var guard = new SingleInstanceGuard(config, GuardLog);
        _guards.Add(guard);
        return new IntakeWorker(Options.Create(Opt), new Repository(config), new LocationResolver(client, apiOpt), guard, Log);
    }

    /// <summary>
    /// Builds an engine-lock guard that belongs to no worker, so a test can hold the lock as another instance would. It
    /// takes no lock until the test asks it to, and whatever it holds is released when the harness is disposed.
    /// </summary>
    public SingleInstanceGuard OtherInstance(string connectionString)
    {
        var guard = new SingleInstanceGuard(Config(connectionString), NullLogger<SingleInstanceGuard>.Instance);
        _guards.Add(guard);
        return guard;
    }

    private static IConfiguration Config(string connectionString) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MimVna"] = connectionString }).Build();

    public string[] Names(string folder) => Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order().ToArray();

    public async ValueTask DisposeAsync()
    {
        foreach (var guard in _guards) await guard.DisposeAsync();
        Directory.Delete(Root, recursive: true);
    }
}

/// <summary>
/// Issue #4: the Inbox scan, which decides when a dropped file is taken. The scan gets its time from the test, so no test
/// waits on a clock. No database is used.
/// </summary>
public sealed class IntakeInboxScanTests : IAsyncLifetime
{
    private static readonly DateTime T0 = new(2026, 1, 5, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Regex Stamped = new(@"^\d{8}-\d{6}_request\.mimjob$");
    private readonly IntakeHarness _h = new();
    private readonly IntakeWorker _worker;

    public IntakeInboxScanTests() => _worker = _h.Worker("Server=unused.invalid;Database=unused;Connect Timeout=1");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private string Drop(string name = "request.mimjob", string text = "synthetic job file")
    {
        var path = Path.Combine(_h.Opt.InboxPath, name);
        File.WriteAllText(path, text);
        return path;
    }

    private void Scan(int secondsAfterT0) => _worker.ScanInbox(T0.AddSeconds(secondsAfterT0));

    private string[] Inbox => _h.Names(_h.Opt.InboxPath);
    private string[] Processing => _h.Names(_h.Opt.ProcessingPath);

    [Fact]
    public void A_file_is_moved_only_after_it_has_stayed_unchanged_for_the_stable_time()
    {
        Drop(text: "synthetic job file");

        Scan(0);
        Scan(9);
        Assert.Equal(new[] { "request.mimjob" }, Inbox);
        Assert.Empty(Processing);

        Scan(10);
        Assert.Empty(Inbox);
        // The prefix is the local time of the move, so only its shape is checked.
        var moved = Assert.Single(Processing);
        Assert.Matches(Stamped, moved);
        Assert.Equal("synthetic job file", File.ReadAllText(Path.Combine(_h.Opt.ProcessingPath, moved)));
    }

    [Theory]
    [InlineData(true)]    // the size changes, the write time does not
    [InlineData(false)]   // the write time changes, the size does not
    public void A_file_that_changes_starts_its_wait_again(bool grows)
    {
        var path = Drop();
        var written = File.GetLastWriteTimeUtc(path);
        Scan(0);
        Scan(5);

        if (grows)
        {
            File.AppendAllText(path, " and more");
            File.SetLastWriteTimeUtc(path, written);
        }
        else
        {
            File.SetLastWriteTimeUtc(path, written.AddMinutes(1));
        }

        Scan(10);   // 10 s after the first sighting, but the change was first seen now
        Scan(19);
        Assert.Equal(new[] { "request.mimjob" }, Inbox);
        Assert.Empty(Processing);

        Scan(20);
        Assert.Empty(Inbox);
        Assert.Single(Processing);
    }

    [Fact]
    public void A_locked_file_stays_in_the_inbox_and_is_moved_at_the_first_scan_after_its_release()
    {
        var path = Drop();
        Scan(0);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Scan(10);
            Assert.Equal(new[] { "request.mimjob" }, Inbox);
            Assert.Empty(Processing);
        }

        Scan(11);   // no new wait: the file never changed
        Assert.Empty(Inbox);
        Assert.Single(Processing);
    }

    [Fact]
    public void Only_files_with_the_job_file_extension_are_taken()
    {
        Drop("notes.txt");
        Drop("request.mimjob.tmp");

        Scan(0);
        Scan(10);

        Assert.Equal(new[] { "notes.txt", "request.mimjob.tmp" }, Inbox);
        Assert.Empty(Processing);
    }

    [Fact]
    public void A_file_that_left_the_inbox_is_forgotten_so_a_new_file_of_that_name_waits_in_full()
    {
        var path = Drop();
        var written = File.GetLastWriteTimeUtc(path);
        Scan(0);
        File.Delete(path);
        Scan(5);

        // A different file with the same name, size and write time.
        Drop();
        File.SetLastWriteTimeUtc(path, written);
        Scan(10);
        Scan(19);
        Assert.Equal(new[] { "request.mimjob" }, Inbox);
        Assert.Empty(Processing);

        Scan(20);
        Assert.Empty(Inbox);
        Assert.Single(Processing);
    }

    [Fact]
    public void A_file_the_worker_has_no_permission_to_move_stays_in_the_inbox_with_a_warning_and_is_moved_once_it_may()
    {
        Drop();
        Scan(0);
        // The account may not create files in Processing, so the move is refused with "access denied", not as a locked file.
        var processing = new DirectoryInfo(_h.Opt.ProcessingPath);
        var acl = processing.GetAccessControl();
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles, AccessControlType.Deny);
        acl.AddAccessRule(deny);
        processing.SetAccessControl(acl);
        try
        {
            var error = Record.Exception(() => Scan(10));

            Assert.Null(error);   // the scan carries on to the files after this one
            Assert.Multiple(
                () => Assert.Equal(new[] { "request.mimjob" }, Inbox),
                () => Assert.Empty(Processing));
            Assert.Equal(new[] { "No permission to move request.mimjob; check the service account's access to Inbox." },
                _h.Log.At(LogLevel.Warning));
        }
        finally
        {
            acl.RemoveAccessRule(deny);
            processing.SetAccessControl(acl);   // also so the harness can delete the root
        }

        Scan(11);   // no new wait: the file never changed
        Assert.Multiple(
            () => Assert.Empty(Inbox),
            () => Assert.Single(Processing));
    }

    [Fact]
    public async Task The_worker_stops_at_start_up_when_a_data_folder_is_missing_and_does_not_create_it()
    {
        Directory.Delete(_h.Opt.ArchivePath);

        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await _worker.StartAsync(CancellationToken.None);
                await _worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(20));
            });
            Assert.Contains(_h.Opt.ArchivePath, ex.Message);
            Assert.False(Directory.Exists(_h.Opt.ArchivePath));
        }
        finally
        {
            await _worker.StopAsync(CancellationToken.None);
            Directory.CreateDirectory(_h.Opt.ArchivePath);   // so the harness can delete the root
        }
    }
}

/// <summary>
/// Issue #4: ingest of the files in Processing, against a real (LocalDB) database and a fake MIM Assistant API. The
/// database is shared with other test classes, so each test's job file carries a unique job name (which also makes its
/// hash unique) and every query filters on that name or on the test's own folder. All identifiers are synthetic.
/// </summary>
[Collection(LocalDbCollection.Name)]
public sealed class IntakeIngestTests : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly LocalDbFixture _db;
    private readonly IntakeHarness _h = new();
    private readonly IntakeWorker _worker;
    private readonly string _jobName = "intake-" + Guid.NewGuid().ToString("N")[..12];

    public IntakeIngestTests(LocalDbFixture db)
    {
        _db = db;
        _worker = _h.Worker(db.ConnectionString);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _h.DisposeAsync();

    /// <summary>A valid job file: two requests for two synthetic patients, so two retrievals.</summary>
    private string JobText(string extraDirectives = "", string destination = "DEST") =>
        $"#!MIMJOB v1\n#MIM --job-name={_jobName}\n#MIM --owner=tester\n#MIM --destination={destination}\n#MIM --modalities=MR\n" +
        extraDirectives + "request_id,mrn,reference_date\nR1,SYNTH0001,2020-01-15\nR2,SYNTH0002,2020-02-20\n";

    /// <summary>Writes a file into Processing under the name the Inbox scan would have given it.</summary>
    private string InProcessing(string name, string text, string stamp = "20260105-120000")
    {
        var path = Path.Combine(_h.Opt.ProcessingPath, $"{stamp}_{name}");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private Task<int> JobCountAsync() => _db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.Job WHERE JobName = @name", new { name = _jobName });

    /// <summary>Jobs that refer to a file in this test's Processing folder, whatever their name.</summary>
    private Task<int> JobsForMyFolderAsync() => _db.ScalarAsync<int>(
        "SELECT COUNT(*) FROM mvr.Job WHERE LEFT(ProcessingFilePath, LEN(@folder)) = @folder", new { folder = _h.Opt.ProcessingPath });

    private string[] Rejected => _h.Names(_h.Opt.RejectedPath);
    private string[] Archive => _h.Names(_h.Opt.ArchivePath);

    /// <summary>Reads the error report of a rejected file; fails when there is none.</summary>
    private string Report(string processingPath)
    {
        var report = Path.Combine(_h.Opt.RejectedPath, Path.GetFileName(processingPath) + ".errors.txt");
        Assert.True(File.Exists(report), "No error report for " + Path.GetFileName(processingPath) + "; Rejected holds: " + string.Join(", ", Rejected));
        return File.ReadAllText(report);
    }

    /// <summary>A rejected file leaves Processing, its original goes to Archive only, and Rejected holds only the report.</summary>
    private void AssertRejected(string processingPath)
    {
        var name = Path.GetFileName(processingPath);
        Assert.False(File.Exists(processingPath), name + " is still in Processing.");
        Assert.Equal(new[] { "rejected_" + name }, Archive);
        Assert.Equal(new[] { name + ".errors.txt" }, Rejected);
    }

    [Fact]
    public async Task A_valid_file_becomes_a_job_and_stays_in_processing()
    {
        var path = InProcessing("request.mimjob", JobText());

        await _worker.IngestProcessingAsync(Ct);

        var job = await _db.ScalarRowAsync<(long JobId, string Status, int RequestCount, string ProcessingFilePath, string Sha, string SourceJson, string DestinationJson)>(
            @"SELECT JobId, Status, RequestCount, ProcessingFilePath, SourceFileSha256, SourceLocationJson, DestinationJson
              FROM mvr.Job WHERE JobName = @name", new { name = _jobName });
        Assert.Equal((JobStatus.Validated, 2, path), (job.Status, job.RequestCount, job.ProcessingFilePath));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(), job.Sha);
        // The locations are the ones MIM listed for the names in the file.
        Assert.Contains("\"aeTitle\":\"SRC\"", job.SourceJson);
        Assert.Contains("\"patientListName\":\"DEST\"", job.DestinationJson);
        Assert.Equal("PENDING,PENDING", await _db.ScalarAsync<string>(
            "SELECT COALESCE(STRING_AGG(Status, ',') WITHIN GROUP (ORDER BY LineNumber), '') FROM mvr.Request WHERE JobId = @JobId", new { job.JobId }));
        Assert.Equal(2, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.Transfer WHERE JobId = @JobId AND Kind = 'RETRIEVE' AND Status = 'PENDING'", new { job.JobId }));
        Assert.Equal("JOB_ACCEPTED", await _db.ScalarAsync<string>(
            "SELECT COALESCE(STRING_AGG(EventType, '|') WITHIN GROUP (ORDER BY AuditEventId), '') FROM mvr.AuditEvent WHERE JobId = @JobId", new { job.JobId }));
        Assert.True(File.Exists(path));
        Assert.Empty(Rejected);
        Assert.Empty(Archive);
    }

    [Fact]
    public async Task A_file_that_is_already_a_job_is_left_alone_by_later_cycles()
    {
        var path = InProcessing("request.mimjob", JobText());

        await _worker.IngestProcessingAsync(Ct);
        await _worker.IngestProcessingAsync(Ct);

        // Without the "no job refers to it yet" check the second cycle would reject the file as a duplicate of itself.
        Assert.Equal(1, await JobCountAsync());
        Assert.True(File.Exists(path));
        Assert.Empty(Rejected);
    }

    [Fact]
    public async Task The_warnings_of_an_accepted_file_are_audited_with_its_job()
    {
        InProcessing("request.mimjob", JobText("#MIM --max-concurrent=5\n"));

        await _worker.IngestProcessingAsync(Ct);

        Assert.Equal("JOB_ACCEPTED|JOB_WARNING:--max-concurrent=5 exceeds the server limit; 1 will be used.", await _db.ScalarAsync<string>(
            @"SELECT COALESCE(STRING_AGG(CASE WHEN a.EventType = 'JOB_WARNING' THEN a.EventType + ':' + a.Detail ELSE a.EventType END, '|')
                WITHIN GROUP (ORDER BY a.AuditEventId), '')
              FROM mvr.AuditEvent a JOIN mvr.Job j ON j.JobId = a.JobId WHERE j.JobName = @name", new { name = _jobName }));
    }

    [Fact]
    public async Task A_file_over_the_size_limit_is_rejected()
    {
        var path = Path.Combine(_h.Opt.ProcessingPath, "20260105-120000_big.mimjob");
        using (var big = new FileStream(path, FileMode.CreateNew)) big.SetLength(JobFileParser.MaxFileBytes + 1);

        await _worker.IngestProcessingAsync(Ct);

        Assert.Contains("The file is larger than 10 MB.", Report(path));
        AssertRejected(path);
        Assert.Equal(0, await JobsForMyFolderAsync());
    }

    [Fact]
    public async Task A_file_identical_to_an_earlier_job_is_rejected_and_the_earlier_file_is_kept()
    {
        var first = InProcessing("a.mimjob", JobText());
        await _worker.IngestProcessingAsync(Ct);
        var jobId = await _db.ScalarAsync<long>("SELECT JobId FROM mvr.Job WHERE JobName = @name", new { name = _jobName });
        var second = InProcessing("b.mimjob", JobText(), stamp: "20260105-120100");

        await _worker.IngestProcessingAsync(Ct);

        Assert.Contains($"An identical file was already submitted as job {jobId}.", Report(second));
        AssertRejected(second);
        Assert.True(File.Exists(first));
        Assert.Equal(1, await JobCountAsync());
    }

    [Fact]
    public async Task A_file_that_fails_validation_is_rejected_before_mim_is_asked_anything()
    {
        var path = InProcessing("request.mimjob", JobText(destination: "ELSEWHERE"));

        await _worker.IngestProcessingAsync(Ct);

        var report = Report(path);
        Assert.Contains("--destination: 'ELSEWHERE' is not on this server's allow-list (DEST).", report);
        Assert.DoesNotContain("SYNTH", report);   // the report is readable by every submitter: no row values
        AssertRejected(path);
        Assert.Equal(0, await JobCountAsync());
        Assert.Equal(0, _h.MimCalls);
    }

    [Fact]
    public async Task A_file_naming_a_location_mim_does_not_list_is_rejected()
    {
        _h.MimAnswers(destination: "Some Other List");
        var path = InProcessing("request.mimjob", JobText());

        await _worker.IngestProcessingAsync(Ct);

        Assert.Contains("--destination (send-to destinations): no RPL location named 'DEST' is available to MIM Assistant.", Report(path));
        AssertRejected(path);
        Assert.Equal(0, await JobCountAsync());
    }

    [Theory]
    [InlineData(false)]   // MIM answers 503
    [InlineData(true)]    // the request times out on the client
    public async Task While_mim_cannot_be_reached_the_file_waits_in_processing_and_is_ingested_once_mim_answers(bool timesOut)
    {
        var path = InProcessing("request.mimjob", JobText());
        var attempts = 0;
        _h.Mim.Get["search-sources"] = () =>
        {
            attempts++;
            return timesOut ? throw new TaskCanceledException("synthetic client timeout") : (HttpStatusCode.ServiceUnavailable, "");
        };

        await _worker.IngestProcessingAsync(Ct);

        // MIM was asked, so the file is still here because of MIM and not because of a set-up problem.
        Assert.Equal(1, attempts);
        Assert.True(File.Exists(path));
        Assert.Empty(Rejected);
        Assert.Empty(Archive);
        Assert.Equal(0, await JobCountAsync());

        _h.MimAnswers();
        await _worker.IngestProcessingAsync(Ct);

        Assert.Equal(1, await JobCountAsync());
        Assert.True(File.Exists(path));
        Assert.Empty(Rejected);
    }

    [Fact]
    public async Task The_running_worker_takes_a_dropped_file_from_the_inbox_to_a_job()
    {
        _h.Opt.FilePollSeconds = 1;
        _h.Opt.FileStableSeconds = 0;
        File.WriteAllText(Path.Combine(_h.Opt.InboxPath, "request.mimjob"), JobText(), new UTF8Encoding(false));

        await _worker.StartAsync(Ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (await JobCountAsync() == 0 && DateTime.UtcNow < deadline) await Task.Delay(200);
        }
        finally
        {
            await _worker.StopAsync(Ct);
        }

        var stored = await _db.ScalarAsync<string>(
            "SELECT COALESCE(MAX(ProcessingFilePath), '') FROM mvr.Job WHERE JobName = @name", new { name = _jobName });
        var taken = Assert.Single(_h.Names(_h.Opt.ProcessingPath));
        Assert.Matches(@"^\d{8}-\d{6}_request\.mimjob$", taken);
        Assert.Equal(Path.Combine(_h.Opt.ProcessingPath, taken), stored);
        Assert.Empty(_h.Names(_h.Opt.InboxPath));
    }

    [Fact]
    public async Task An_unexpected_error_rejects_the_file_with_a_generic_message_and_the_details_go_to_the_log_only()
    {
        var path = InProcessing("request.mimjob", JobText());
        // Not one of the failures intake treats as "MIM cannot be reached" or as transient.
        _h.Mim.Get["search-sources"] = () => throw new InvalidOperationException("synthetic detail, not for submitters");

        await _worker.IngestProcessingAsync(Ct);

        AssertRejected(path);
        var report = Report(path);
        var errors = _h.Log.Entries.Where(e => e.Level == LogLevel.Error).ToArray();
        Assert.Multiple(
            () => Assert.Contains("Internal error while processing this file (InvalidOperationException). " +
                                  "Contact the service administrator; details are in the service event log.", report),
            () => Assert.DoesNotContain("synthetic detail", report),   // the report is readable by every submitter
            () => Assert.Equal(new[] { $"Ingesting {Path.GetFileName(path)} failed; rejecting it." }, errors.Select(e => e.Message)),
            () => Assert.Equal(new[] { "synthetic detail, not for submitters" }, errors.Select(e => e.Exception?.Message)));
    }

    [Fact]
    public async Task A_worker_without_the_engine_lock_stays_idle_and_takes_over_once_the_lock_is_released()
    {
        const string refused = "Another MimVnaRetrieval instance holds the engine lock for this database; this instance will stay idle.";
        _h.Opt.FilePollSeconds = 1;
        _h.Opt.FileStableSeconds = 0;
        var other = _h.OtherInstance(_db.ConnectionString);
        Assert.True(await other.EnsureHeldAsync(Ct));
        File.WriteAllText(Path.Combine(_h.Opt.InboxPath, "request.mimjob"), JobText(), new UTF8Encoding(false));

        await _worker.StartAsync(Ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!_h.GuardLog.At(LogLevel.Error).Contains(refused) && DateTime.UtcNow < deadline) await Task.Delay(100);
            // The worker has been refused the lock. Four more poll periods: a worker that carried on regardless would
            // need two scans to move the file, so a shorter wait could not show it.
            await Task.Delay(TimeSpan.FromSeconds(4));

            var jobsWhileIdle = await JobCountAsync();
            Assert.Multiple(
                () => Assert.Equal(new[] { refused }, _h.GuardLog.At(LogLevel.Error)),   // refused every cycle, logged once
                () => Assert.Equal(new[] { "request.mimjob" }, _h.Names(_h.Opt.InboxPath)),
                () => Assert.Empty(_h.Names(_h.Opt.ProcessingPath)),
                () => Assert.Equal(0, jobsWhileIdle));

            await other.DisposeAsync();   // the other instance stops
            deadline = DateTime.UtcNow.AddSeconds(30);
            while (await JobCountAsync() == 0 && DateTime.UtcNow < deadline) await Task.Delay(200);
        }
        finally
        {
            await _worker.StopAsync(Ct);
        }

        var jobs = await JobCountAsync();
        Assert.Multiple(
            () => Assert.Equal(1, jobs),
            () => Assert.Empty(_h.Names(_h.Opt.InboxPath)),
            () => Assert.Contains("Single-instance lock acquired; resuming work.", _h.GuardLog.At(LogLevel.Warning)));
    }
}
