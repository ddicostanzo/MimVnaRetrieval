using System.Net;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// Engine behaviour against a real (LocalDB) database and a fake MIM Assistant API.
/// Each test gets its own database because an engine pass processes every row in it.
/// All identifiers are synthetic.
/// </summary>
public sealed class OrchestratorTests : IAsyncLifetime
{
    private const string Rule = "MIM Assistant API Rule Transfer (test)";
    private readonly LocalDbFixture _db = new();
    private readonly string _root = Directory.CreateTempSubdirectory("mvr-test-").FullName;
    private readonly FakeMim _mim = new();
    /// <summary>The log of every engine the test builds. A refused update writes nothing to the database, so its log line is the only record.</summary>
    private readonly CapturingLogger<Orchestrator> _log = new();
    private string _tokenFile = "";

    /// <summary>The engine's warnings so far, in order.</summary>
    private string[] Warnings => _log.At(LogLevel.Warning);

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _tokenFile = Path.Combine(_root, "token.bin");
        TokenStore.Save(_tokenFile, "synthetic-test-token-" + new string('x', 20));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>Builds an engine over the test database and the fake MIM. <paramref name="repo"/> replaces the default repository, for a test that must tell the engine's SQL connections from its own.</summary>
    private Orchestrator Engine(ServiceOptions? opt = null, Repository? repo = null)
    {
        opt ??= new ServiceOptions();
        foreach (var (name, set) in new (string, Action<string>)[]
                 {
                     ("Inbox", p => opt.InboxPath = p), ("Processing", p => opt.ProcessingPath = p),
                     ("Completed", p => opt.CompletedPath = p), ("Rejected", p => opt.RejectedPath = p), ("Archive", p => opt.ArchivePath = p)
                 })
        {
            var p = Path.Combine(_root, name);
            Directory.CreateDirectory(p);
            set(p);
        }
        var apiOpt = Options.Create(new MimApiOptions { TokenFile = _tokenFile, BaseUrl = "https://mim.test/api/" });
        repo ??= _db.CreateRepository();
        var client = new MimAssistantClient(_mim, new TokenProvider(apiOpt), apiOpt, NullLogger<MimAssistantClient>.Instance);
        var guard = new SingleInstanceGuard(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MimVna"] = _db.ConnectionString }).Build(),
            NullLogger<SingleInstanceGuard>.Instance);
        return new Orchestrator(Options.Create(opt), repo,
            client, new ResultWriter(Options.Create(opt), repo, NullLogger<ResultWriter>.Instance), guard, _log);
    }

    private async Task<long> SubmittedTransferAsync(long jobId, string mimJobId)
    {
        var id = await _db.SeedTransferAsync(jobId, TransferStatus.Submitted);
        await _db.ExecAsync("UPDATE mvr.Transfer SET MimJobId = @mimJobId, SubmittedAt = SYSDATETIMEOFFSET() WHERE TransferId = @id", new { mimJobId, id });
        return id;
    }

    /// <summary>Synthetic series UID under the reserved sample root; tests name series by suffix ("9.1").</summary>
    private static string Uid(string suffix) => "1.2.3.4.5." + suffix;

    /// <summary>Seeds a COPYING request (synthetic MRN) and returns its key.</summary>
    private async Task<long> CopyingRequestAsync(long jobId, string requestId) =>
        await _db.ScalarAsync<long>(@"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
            OUTPUT INSERTED.RequestPk VALUES (@jobId, @requestId, 2, 'SYNTH0001', '2016-02-01', '2016-01-01', '2016-03-01', 'COPYING')",
            new { jobId, requestId });

    /// <summary>Points a request's series (by suffix, all MR) at a COPY transfer.</summary>
    private async Task SeriesForCopyAsync(long request, long transfer, params string[] suffixes)
    {
        foreach (var s in suffixes)
            await _db.ExecAsync(@"INSERT INTO mvr.RequestSeries (RequestPk, SeriesInstanceUid, Modality, Selected, Reason, CopyTransferId)
                VALUES (@request, @uid, 'MR', 1, 'SELECTED', @transfer)", new { request, uid = Uid(s), transfer });
    }

    /// <summary>Seeds a COPYING request and a SUBMITTED COPY transfer it created, meant to move the given series (all MR).</summary>
    private async Task<(long Request, long Transfer)> SubmittedCopyAsync(long jobId, string mimJobId, params string[] suffixes)
    {
        var t = await SubmittedTransferAsync(jobId, mimJobId);
        var request = await CopyingRequestAsync(jobId, "R-" + mimJobId);
        await _db.ExecAsync("UPDATE mvr.Transfer SET Kind = 'COPY', RequestPk = @request, ExpectedSeriesCount = @n WHERE TransferId = @t",
            new { request, n = suffixes.Length, t });
        await SeriesForCopyAsync(request, t, suffixes);
        return (request, t);
    }

    /// <summary>A FINISHED copy job history listing the given series (by suffix).</summary>
    private static string CopyHistory(string jobId, params string[] suffixes) => JsonSerializer.Serialize(new
    {
        jobId,
        ruleName = Rule,
        status = "FINISHED",
        series = suffixes.Select(s => new Dictionary<string, string> { ["SeriesInstanceUID"] = Uid(s), ["Modality"] = "MR" }).ToArray()
    });

    private async Task<(string Status, string? Message)> RequestAsync(long request) =>
        await _db.ScalarRowAsync<(string, string?)>("SELECT Status, Message FROM mvr.Request WHERE RequestPk = @request", new { request });

    private async Task<long> UnknownRetrievalAsync(long jobId, int minutesAgo, int attempts = 1)
    {
        var id = await _db.SeedTransferAsync(jobId, TransferStatus.Unknown);
        await _db.ExecAsync(@"UPDATE mvr.Transfer SET Mrn = 'TEST0001', Modality = 'MR', WindowStart = '2016-01-01', WindowEnd = '2016-03-01',
            Attempts = @attempts, SubmittedAt = DATEADD(MINUTE, -@minutesAgo, SYSDATETIMEOFFSET()) WHERE TransferId = @id",
            new { attempts, minutesAgo, id });
        return id;
    }

    private static object History(string jobId, string status, bool withSeries, int minutesAgo = 14) => new
    {
        jobId,
        ruleName = Rule,
        status,
        patientId = "TEST0001",
        receivedTime = MimTime.Format(DateTimeOffset.Now.AddMinutes(-minutesAgo)),
        sourceIdentifier = new { aeTitle = "SRCAE" },
        series = withSeries
            ? new[] { new Dictionary<string, string> { ["SeriesInstanceUID"] = "1.2.3." + jobId, ["StudyDateTime"] = "2016-02-01T10:00:00.000-0500", ["Modality"] = "MR" } }
            : Array.Empty<Dictionary<string, string>>()
    };

    // M-a / M-b ------------------------------------------------------------------------------

    [Fact]
    public async Task Polling_continues_past_a_transfer_whose_history_is_unreadable()
    {
        var job = await _db.SeedJobAsync();
        var bad = await SubmittedTransferAsync(job, "J-BAD");
        var ok = await SubmittedTransferAsync(job, "J-OK");
        _mim.Get["job-history/J-BAD"] = () => (HttpStatusCode.OK, "<html>Sign in</html>");
        _mim.Get["job-history/J-OK"] = () => (HttpStatusCode.OK, JsonSerializer.Serialize(History("J-OK", "FINISHED", withSeries: true)));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        Assert.Equal(TransferStatus.Submitted, (await _db.GetTransferAsync(bad)).Status);
        Assert.Equal(TransferStatus.Finished, (await _db.GetTransferAsync(ok)).Status);
    }

    [Fact]
    public async Task Polling_with_an_unreadable_token_is_deferred_not_fatal()
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-1");
        File.Delete(_tokenFile);

        await Engine().PollSubmittedAsync(CancellationToken.None); // must not throw

        Assert.Equal(TransferStatus.Submitted, (await _db.GetTransferAsync(t)).Status);
    }

    // Issue #1: COPY job history listing fewer series than were sent ---------------------------

    [Fact]
    public async Task A_copy_whose_history_lists_fewer_series_finishes_with_a_warning()
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2", "9.3", "9.4", "9.5");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1", "9.2", "9.3", "9.4"));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Finished, rec.Status);
        Assert.Contains("lists 4 of 5 series", rec.FailureReason);
        Assert.Contains("1 MR", rec.FailureReason);
        Assert.DoesNotContain("1.2.3.4.5", rec.FailureReason);
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @t AND EventType = 'COPY_SERIES_UNLISTED'", new { t }));
    }

    [Theory]
    [InlineData("9.1", "9.1")]        // a requested series listed twice
    [InlineData("9.1", "8.8")]        // a series that was not requested
    public async Task Only_distinct_requested_series_count_toward_a_copy(string listedA, string listedB)
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", listedA, listedB));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Finished, rec.Status);
        Assert.Contains("lists 1 of 2 series", rec.FailureReason);
    }

    [Fact]
    public async Task A_copy_whose_history_lists_every_requested_series_finishes_cleanly()
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.2", "9.1"));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Finished, rec.Status);
        Assert.True(string.IsNullOrEmpty(rec.FailureReason), rec.FailureReason);
    }

    [Fact]
    public async Task A_copy_whose_history_lists_none_of_the_requested_series_fails()
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "8.8"));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        Assert.Equal(TransferStatus.Failed, (await _db.GetTransferRecordAsync(t)).Status);
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @t AND EventType = 'TRANSFER_FAILED'", new { t }));
    }

    [Fact]
    public async Task A_request_whose_copy_finished_with_a_warning_completes_and_carries_it()
    {
        var job = await _db.SeedJobAsync();
        var (request, _) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        await _db.ExecAsync("UPDATE mvr.Request SET Message = N'Selected 1 study.' WHERE RequestPk = @request", new { request });
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);
        await engine.CloseRequestsAsync(CancellationToken.None);

        var (status, message) = await RequestAsync(request);
        Assert.Equal(RequestStatus.Completed, status);
        Assert.StartsWith("Selected 1 study.", message);
        Assert.Contains("lists 1 of 2 series", message);
    }

    [Fact]
    public async Task A_shared_copy_warns_only_the_requests_whose_own_series_were_unlisted()
    {
        // Request A created the copy for 9.1-9.3; request B selected 9.1 too and points at the same transfer.
        var job = await _db.SeedJobAsync();
        var (a, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2", "9.3");
        var b = await CopyingRequestAsync(job, "R-B");
        await SeriesForCopyAsync(b, t, "9.1");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1", "9.2"));
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);
        await engine.CloseRequestsAsync(CancellationToken.None);

        var (aStatus, aMessage) = await RequestAsync(a);
        var (bStatus, bMessage) = await RequestAsync(b);
        Assert.Equal(RequestStatus.Completed, aStatus);
        Assert.Contains("lists 2 of 3 series", aMessage);
        Assert.Equal(RequestStatus.Completed, bStatus);
        Assert.True(string.IsNullOrEmpty(bMessage), bMessage);
    }

    // Issue #14: the warned-copy mark, its audit event and the request warnings are written together -------------

    [Fact]
    public async Task A_failed_request_warning_leaves_the_copy_submitted_with_nothing_written()
    {
        // Two requests share the copy and both have unlisted series; writing the second request's warning fails.
        var job = await _db.SeedJobAsync();
        var (a, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        var b = await CopyingRequestAsync(job, "R-B");
        await SeriesForCopyAsync(b, t, "9.1", "9.3");
        await _db.ExecAsync("UPDATE mvr.Transfer SET ExpectedSeriesCount = 3 WHERE TransferId = @t", new { t });
        var failing = Math.Max(a, b);
        await _db.ExecAsync($@"CREATE TRIGGER mvr.TestFailRequestUpdate ON mvr.Request AFTER UPDATE AS
            IF EXISTS (SELECT 1 FROM inserted WHERE RequestPk = {failing}) THROW 50000, 'injected failure', 1;");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1")); // A misses 9.2, B misses 9.3
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);

        Assert.Equal(TransferStatus.Submitted, (await _db.GetTransferAsync(t)).Status);
        Assert.Equal(0, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @t AND EventType = 'COPY_SERIES_UNLISTED'", new { t }));
        Assert.Null((await RequestAsync(a)).Message);
        Assert.Null((await RequestAsync(b)).Message);

        await _db.ExecAsync("DROP TRIGGER mvr.TestFailRequestUpdate");
        await engine.PollSubmittedAsync(CancellationToken.None);

        Assert.Equal(TransferStatus.Finished, (await _db.GetTransferAsync(t)).Status);
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @t AND EventType = 'COPY_SERIES_UNLISTED'", new { t }));
        foreach (var r in new[] { a, b })
        {
            var message = (await RequestAsync(r)).Message ?? "";
            Assert.Equal(1, message.Split("lists 1 of 2 series").Length - 1);
        }
    }

    [Fact]
    public async Task A_failed_unlisted_audit_leaves_the_copy_submitted_with_nothing_written()
    {
        var job = await _db.SeedJobAsync();
        var (request, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        await _db.ExecAsync(@"CREATE TRIGGER mvr.TestFailUnlistedAudit ON mvr.AuditEvent AFTER INSERT AS
            IF EXISTS (SELECT 1 FROM inserted WHERE EventType = 'COPY_SERIES_UNLISTED') THROW 50000, 'injected failure', 1;");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, rec.Status);
        Assert.Null(rec.FailureReason);
        Assert.Null((await RequestAsync(request)).Message);

        await _db.ExecAsync("DROP TRIGGER mvr.TestFailUnlistedAudit");
        await engine.PollSubmittedAsync(CancellationToken.None);

        Assert.Equal(TransferStatus.Finished, (await _db.GetTransferAsync(t)).Status);
        Assert.Contains("lists 1 of 2 series", (await RequestAsync(request)).Message);
    }

    // Issue #25: the FAILED mark of a copy with no listed series and its audit event are written together -------

    [Fact]
    public async Task A_failed_audit_leaves_a_copy_with_no_listed_series_submitted()
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        await _db.ExecAsync(@"CREATE TRIGGER mvr.TestFailTransferFailedAudit ON mvr.AuditEvent AFTER INSERT AS
            IF EXISTS (SELECT 1 FROM inserted WHERE EventType = 'TRANSFER_FAILED') THROW 50000, 'injected failure', 1;");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "8.8"));
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, rec.Status);
        Assert.Null(rec.FailureReason);

        await _db.ExecAsync("DROP TRIGGER mvr.TestFailTransferFailedAudit");
        await engine.PollSubmittedAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Contains("lists none of the 2 series", rec.FailureReason);
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @t AND EventType = 'TRANSFER_FAILED'", new { t }));
    }

    // The same for the other state changes of a transfer that carry an audit event: a failed audit insert leaves the
    // transfer as it was, and the next pass writes both -------------------------------------------------------------

    /// <summary>Makes every insert of one audit event type (for one job only, when given) fail, until <see cref="AllowAuditAsync"/>.</summary>
    private Task FailAuditAsync(string eventType, long? jobId = null) => _db.ExecAsync($@"CREATE TRIGGER mvr.TestFailAudit ON mvr.AuditEvent AFTER INSERT AS
        IF EXISTS (SELECT 1 FROM inserted WHERE EventType = '{eventType}'{(jobId is null ? "" : $" AND JobId = {jobId}")}) THROW 50000, 'injected failure', 1;");

    private Task AllowAuditAsync() => _db.ExecAsync("DROP TRIGGER mvr.TestFailAudit");

    /// <summary>The details of a transfer's audit events of one type, joined by '|'; empty for none.</summary>
    private Task<string> AuditDetailsAsync(long t, string eventType) => _db.ScalarAsync<string>(
        @"SELECT COALESCE(STRING_AGG(Detail, '|') WITHIN GROUP (ORDER BY AuditEventId), '') FROM mvr.AuditEvent
          WHERE TransferId = @t AND EventType = @eventType", new { t, eventType });

    [Fact]
    public async Task A_failed_audit_leaves_a_transfer_whose_mim_job_failed_submitted()
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-F");
        _mim.Get["job-history/J-F"] = () => (HttpStatusCode.OK, JsonSerializer.Serialize(
            new { jobId = "J-F", ruleName = Rule, status = "FAILED", failureReason = "synthetic failure" }));
        await FailAuditAsync("TRANSFER_FAILED");
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, rec.Status);
        Assert.Null(rec.FailureReason);

        await AllowAuditAsync();
        await engine.PollSubmittedAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Equal("FAILED", rec.MimStatus);
        Assert.Equal("FAILED: synthetic failure", rec.FailureReason);
        Assert.Equal("FAILED: synthetic failure", await AuditDetailsAsync(t, "TRANSFER_FAILED"));
    }

    [Fact]
    public async Task A_failed_audit_leaves_a_stalled_transfer_submitted()
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-S");
        await _db.ExecAsync("UPDATE mvr.Transfer SET SubmittedAt = DATEADD(MINUTE, -300, SYSDATETIMEOFFSET()) WHERE TransferId = @t", new { t });
        _mim.Get["job-history/J-S"] = () => (HttpStatusCode.OK, JsonSerializer.Serialize(new { jobId = "J-S", ruleName = Rule, status = "RUNNING" }));
        await FailAuditAsync("TRANSFER_STALLED");
        var engine = Engine(); // a retrieval stalls after 240 minutes by default

        await engine.PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, rec.Status);
        Assert.Null(rec.FailureReason);

        await AllowAuditAsync();
        await engine.PollSubmittedAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Equal("RUNNING", rec.MimStatus);
        Assert.StartsWith("Still RUNNING after 30", rec.FailureReason);
        Assert.Equal(rec.FailureReason, await AuditDetailsAsync(t, "TRANSFER_STALLED"));
        Assert.Equal("", await AuditDetailsAsync(t, "TRANSFER_FAILED"));
    }

    [Fact]
    public async Task A_failed_audit_leaves_a_transfer_held_past_the_stall_limit_unknown()
    {
        // An active MIM job with no series listed could be this transfer's, so it is held, then failed past the stall limit.
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 300);
        _mim.RecentActivity["RUNNING"] = new[] { History("J-P", "RUNNING", withSeries: false, minutesAgo: 299) };
        await FailAuditAsync("TRANSFER_FAILED");
        var engine = Engine();

        await engine.ReconcileUnknownAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Unknown, rec.Status);
        Assert.Null(rec.FailureReason);

        await AllowAuditAsync();
        await engine.ReconcileUnknownAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.StartsWith("1 unattributed MIM job(s) could belong to this transfer", rec.FailureReason);
        Assert.Equal(rec.FailureReason, await AuditDetailsAsync(t, "TRANSFER_FAILED"));
    }

    [Fact]
    public async Task A_failed_audit_leaves_a_transfer_due_for_resubmission_unknown()
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15, attempts: 1);
        await FailAuditAsync("RESUBMIT");
        var engine = Engine();

        await engine.ReconcileUnknownAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Unknown, rec.Status);
        Assert.Null(rec.FailureReason);

        await AllowAuditAsync();
        await engine.ReconcileUnknownAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Pending, rec.Status);
        Assert.Equal("No MIM job found after an uncertain submission; resubmitting.", rec.FailureReason);
        Assert.Equal("Attempt 1 produced no MIM job within 10 min.", await AuditDetailsAsync(t, "RESUBMIT"));
    }

    [Fact]
    public async Task A_failed_audit_leaves_a_transfer_out_of_attempts_unknown()
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15, attempts: 3); // MaxSubmitAttempts is 3 by default
        await FailAuditAsync("TRANSFER_FAILED");
        var engine = Engine();

        await engine.ReconcileUnknownAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Unknown, rec.Status);
        Assert.Null(rec.FailureReason);

        await AllowAuditAsync();
        await engine.ReconcileUnknownAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.StartsWith("Submission outcome unknown after 3 attempts", rec.FailureReason);
        Assert.Equal(rec.FailureReason, await AuditDetailsAsync(t, "TRANSFER_FAILED"));
        Assert.Equal("", await AuditDetailsAsync(t, "RESUBMIT"));
    }

    // Issue #27: the five state changes that wrote their audit event as a separate call -----------------------------

    private const string RejectedBody = "{\"machineParsableError\":\"BAD_FILTER\",\"userFriendlyMessage\":\"synthetic\"}";
    private const string CancelledDetail =
        "Pending work cancelled. Transfers already submitted to MIM continue to completion and are still tracked.";

    /// <summary>Gives a transfer a new claim token, as another engine instance that claimed it again would. Synchronous: it runs inside a fake MIM answer.</summary>
    private void TakeClaim(long t)
    {
        using var cn = new Microsoft.Data.SqlClient.SqlConnection(_db.ConnectionString);
        cn.Open();
        using var cmd = new Microsoft.Data.SqlClient.SqlCommand($"UPDATE mvr.Transfer SET ClaimToken = NEWID() WHERE TransferId = {t}", cn);
        Assert.Equal(1, cmd.ExecuteNonQuery());
    }

    /// <summary>Makes a transfer's submission 15 minutes old: past the reconciliation grace period, so a row still UNKNOWN would be resubmitted.</summary>
    private Task AgeSubmissionAsync(long t) =>
        _db.ExecAsync("UPDATE mvr.Transfer SET SubmittedAt = DATEADD(MINUTE, -15, SYSDATETIMEOFFSET()) WHERE TransferId = @t", new { t });

    /// <summary>A job's own audit events (no transfer) as "TYPE:detail", in order, joined by '|'; empty for none.</summary>
    private Task<string> JobAuditAsync(long job) => _db.ScalarAsync<string>(
        @"SELECT COALESCE(STRING_AGG(EventType + ':' + Detail, '|') WITHIN GROUP (ORDER BY AuditEventId), '') FROM mvr.AuditEvent
          WHERE JobId = @job AND TransferId IS NULL", new { job });

    // TRANSFER_REJECTED and MIM_JOB_ID_CONFLICT: MIM has answered, so the FAILED mark never depends on the audit event.

    [Fact]
    public async Task A_rejected_transfer_fails_with_one_audit_event_holding_the_reason()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () => (HttpStatusCode.BadRequest, RejectedBody);

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        var audit = await AuditDetailsAsync(t, "TRANSFER_REJECTED");
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Failed, rec.Status),
            () => Assert.StartsWith("BAD_FILTER: ", rec.FailureReason),
            () => Assert.Equal(rec.FailureReason, audit),
            () => Assert.Empty(Warnings));   // the refusal warning is for a mark that was not written
    }

    [Fact]
    public async Task A_failed_audit_leaves_a_rejected_transfer_failed_and_it_is_not_sent_again()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () => (HttpStatusCode.BadRequest, RejectedBody);
        await FailAuditAsync("TRANSFER_REJECTED");
        var engine = Engine();

        var error = await Record.ExceptionAsync(() => engine.SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None));

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.StartsWith("BAD_FILTER: ", rec.FailureReason);
        Assert.Equal("", await AuditDetailsAsync(t, "TRANSFER_REJECTED"));
        Assert.Contains("injected failure", error?.Message); // the pass reports the failed audit; it does not hide it

        await AllowAuditAsync();
        await AgeSubmissionAsync(t);
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        await engine.SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        Assert.Equal(1, _mim.PostCount);
        Assert.Equal(TransferStatus.Failed, (await _db.GetTransferAsync(t)).Status);
    }

    [Fact]
    public async Task A_rejection_whose_mark_is_refused_is_logged_as_a_warning_and_writes_no_audit_event()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () =>
        {
            TakeClaim(t); // while the POST is in flight, the row passes to another claim
            return (HttpStatusCode.BadRequest, RejectedBody);
        };

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        var audit = await AuditDetailsAsync(t, "TRANSFER_REJECTED");
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Unknown, rec.Status),
            () => Assert.Null(rec.FailureReason),
            () => Assert.Equal("", audit),
            () => Assert.Equal(new[] { $"Job {job}: transfer {t} was no longer in flight under this claim; MIM's rejection (BAD_FILTER) was not recorded on it." }, Warnings));
    }

    // Issue #37: the three NO_SERIES outcomes of the submit pass, applied and refused ---------------------------------

    private const string NoSeriesBody = "{\"machineParsableError\":\"NO_SERIES\",\"userFriendlyMessage\":\"synthetic\"}";
    private const string CopyRetryReason = "Series not yet found in the staging list; retrying.";
    private const string CopyNotFoundReason = "Selected series were not found in the staging list.";

    /// <summary>Seeds a PENDING COPY transfer that has already used <paramref name="attempts"/> submissions.</summary>
    private async Task<long> PendingCopyAsync(long job, int attempts)
    {
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending, "COPY");
        await _db.ExecAsync("UPDATE mvr.Transfer SET Attempts = @attempts WHERE TransferId = @t", new { attempts, t });
        return t;
    }

    [Fact]
    public async Task A_retrieval_answered_no_series_ends_no_series_without_a_warning()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () => (HttpStatusCode.BadRequest, NoSeriesBody);

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.NoSeries, rec.Status),
            () => Assert.Empty(Warnings));   // the refusal warning is for a mark that was not written
    }

    [Fact]
    public async Task A_retrieval_no_series_mark_that_is_refused_is_logged_as_a_warning()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () =>
        {
            TakeClaim(t); // while the POST is in flight, the row passes to another claim
            return (HttpStatusCode.BadRequest, NoSeriesBody);
        };

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Unknown, rec.Status),
            () => Assert.Null(rec.FailureReason),
            () => Assert.Equal(new[] { $"Job {job}: transfer {t} was no longer in flight under this claim; MIM's answer (NO_SERIES) was not recorded on it." }, Warnings));
    }

    [Fact]
    public async Task A_copy_answered_no_series_before_its_last_attempt_is_requeued_without_a_warning()
    {
        var job = await _db.SeedJobAsync();
        var t = await PendingCopyAsync(job, attempts: 0);
        _mim.Post = () => (HttpStatusCode.BadRequest, NoSeriesBody);

        await Engine().SubmitPendingAsync("COPY", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Pending, rec.Status),
            () => Assert.Equal(1, rec.Attempts),
            () => Assert.True(rec.NextAttemptAt > DateTimeOffset.Now, $"NextAttemptAt {rec.NextAttemptAt} is not in the future"),
            () => Assert.Equal(CopyRetryReason, rec.FailureReason),
            () => Assert.Empty(Warnings));
    }

    [Fact]
    public async Task A_copy_requeue_that_is_refused_is_logged_as_a_warning()
    {
        var job = await _db.SeedJobAsync();
        var t = await PendingCopyAsync(job, attempts: 0);
        _mim.Post = () =>
        {
            TakeClaim(t);
            return (HttpStatusCode.BadRequest, NoSeriesBody);
        };

        await Engine().SubmitPendingAsync("COPY", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Unknown, rec.Status),
            () => Assert.Null(rec.FailureReason),
            () => Assert.Equal(new[] { $"Job {job}: transfer {t} was no longer UNKNOWN under this claim; the retry after MIM's answer (NO_SERIES) was not scheduled." }, Warnings));
    }

    [Fact]
    public async Task A_copy_answered_no_series_on_its_last_attempt_fails_without_a_warning()
    {
        var job = await _db.SeedJobAsync();
        var t = await PendingCopyAsync(job, attempts: 2); // MaxSubmitAttempts is 3 by default
        _mim.Post = () => (HttpStatusCode.BadRequest, NoSeriesBody);

        await Engine().SubmitPendingAsync("COPY", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Failed, rec.Status),
            () => Assert.Equal(CopyNotFoundReason, rec.FailureReason),
            () => Assert.Empty(Warnings));
    }

    [Fact]
    public async Task A_copy_failed_mark_on_its_last_attempt_that_is_refused_is_logged_as_a_warning()
    {
        var job = await _db.SeedJobAsync();
        var t = await PendingCopyAsync(job, attempts: 2);
        _mim.Post = () =>
        {
            TakeClaim(t);
            return (HttpStatusCode.BadRequest, NoSeriesBody);
        };

        await Engine().SubmitPendingAsync("COPY", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Unknown, rec.Status),
            () => Assert.Null(rec.FailureReason),
            () => Assert.Equal(new[] { $"Job {job}: transfer {t} was no longer in flight under this claim; MIM's answer (NO_SERIES) on its last attempt was not recorded on it." }, Warnings));
    }

    // Issue #39: the eight settling updates of the poll pass, applied and refused ------------------------------------

    /// <summary>Answers the GET of one job history. When <paramref name="refused"/>, the row first passes to another claim: the pass has already read it.</summary>
    private void AnswerHistory(string mimJobId, long t, bool refused, HttpStatusCode status, string body) =>
        _mim.Get[$"job-history/{mimJobId}"] = () =>
        {
            if (refused) TakeClaim(t);
            return (status, body);
        };

    /// <summary>Makes a transfer's submission 300 minutes old: past both stall limits.</summary>
    private Task StallAsync(long t) =>
        _db.ExecAsync("UPDATE mvr.Transfer SET SubmittedAt = DATEADD(MINUTE, -300, SYSDATETIMEOFFSET()) WHERE TransferId = @t", new { t });

    /// <summary>Seeds a SUBMITTED COPY transfer with no stored series (mvr.RequestSeries) that expects <paramref name="expected"/> series.</summary>
    private async Task<long> SubmittedCopyWithoutSeriesAsync(long job, string mimJobId, int expected)
    {
        var t = await SubmittedTransferAsync(job, mimJobId);
        await _db.ExecAsync("UPDATE mvr.Transfer SET Kind = 'COPY', ExpectedSeriesCount = @expected WHERE TransferId = @t", new { expected, t });
        return t;
    }

    /// <summary>
    /// Runs one poll pass and checks its outcome. Applied: the transfer is <paramref name="applied"/>, the
    /// <paramref name="auditType"/> event (if any) was written, and nothing was logged. Refused: the transfer is still
    /// SUBMITTED with no reason and no <paramref name="auditType"/> event, and the only warning is <paramref name="warning"/>.
    /// </summary>
    private async Task PollAndCheckAsync(long t, bool refused, string applied, string? auditType, string warning)
    {
        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        var audit = auditType is null ? null : await AuditDetailsAsync(t, auditType);
        if (refused)
            Assert.Multiple(
                () => Assert.Equal(TransferStatus.Submitted, rec.Status),
                () => Assert.Null(rec.FailureReason),
                () => Assert.True(audit is null or "", $"audit event written: {audit}"),
                () => Assert.Equal(new[] { warning }, Warnings));
        else
            Assert.Multiple(
                () => Assert.Equal(applied, rec.Status),
                () => Assert.True(audit is null || audit.Length > 0, $"no {auditType} event"),
                () => Assert.Empty(Warnings));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_missing_job_history_past_the_stall_limit_fails_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-M");
        await StallAsync(t);
        AnswerHistory("J-M", t, refused, HttpStatusCode.NotFound, "");

        await PollAndCheckAsync(t, refused, TransferStatus.Failed, null,
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FAILED mark for its missing MIM job history was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_finished_retrieval_finishes_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-R");
        AnswerHistory("J-R", t, refused, HttpStatusCode.OK, JsonSerializer.Serialize(History("J-R", "FINISHED", withSeries: true)));

        await PollAndCheckAsync(t, refused, TransferStatus.Finished, null,
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FINISHED mark and the series MIM listed were not recorded on it.");
        // Issue #43: the series are stored in the same transaction as the guarded mark, so a refused mark stores none.
        var stored = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.RetrievedSeries WHERE TransferId = @t", new { t });
        var seriesCount = await _db.ScalarAsync<int>("SELECT COALESCE(SeriesCount, -1) FROM mvr.Transfer WHERE TransferId = @t", new { t });
        Assert.Multiple(
            () => Assert.Equal(refused ? 0 : 1, stored),
            () => Assert.Equal(refused ? -1 : 1, seriesCount));
    }

    [Fact]
    public async Task A_failed_series_insert_leaves_a_finished_retrieval_submitted_and_the_next_poll_finishes_it()
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-R");
        _mim.Get["job-history/J-R"] = () => (HttpStatusCode.OK, JsonSerializer.Serialize(History("J-R", "FINISHED", withSeries: true)));
        await _db.ExecAsync("CREATE TRIGGER mvr.TestFailSeries ON mvr.RetrievedSeries AFTER INSERT AS THROW 50000, 'injected failure', 1;");
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        var stored = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.RetrievedSeries WHERE TransferId = @t", new { t });
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Submitted, rec.Status),
            () => Assert.Equal(0, stored));

        await _db.ExecAsync("DROP TRIGGER mvr.TestFailSeries");
        await engine.PollSubmittedAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        stored = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.RetrievedSeries WHERE TransferId = @t", new { t });
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Finished, rec.Status),
            () => Assert.Equal(1, stored));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_without_stored_series_short_of_the_count_fails_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedCopyWithoutSeriesAsync(job, "J-C", expected: 2);
        AnswerHistory("J-C", t, refused, HttpStatusCode.OK, CopyHistory("J-C", "9.1"));

        await PollAndCheckAsync(t, refused, TransferStatus.Failed, null,
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FAILED mark for a job history that lists fewer series than expected was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_without_stored_series_at_the_count_finishes_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedCopyWithoutSeriesAsync(job, "J-C", expected: 2);
        AnswerHistory("J-C", t, refused, HttpStatusCode.OK, CopyHistory("J-C", "9.1", "9.2"));

        await PollAndCheckAsync(t, refused, TransferStatus.Finished, null,
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FINISHED mark for a job history that lists the expected number of series was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_listing_every_requested_series_finishes_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        AnswerHistory("J-C", t, refused, HttpStatusCode.OK, CopyHistory("J-C", "9.1", "9.2"));

        await PollAndCheckAsync(t, refused, TransferStatus.Finished, null,
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FINISHED mark for a job history that lists every requested series was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_transfer_whose_mim_job_failed_fails_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-F");
        AnswerHistory("J-F", t, refused, HttpStatusCode.OK,
            JsonSerializer.Serialize(new { jobId = "J-F", ruleName = Rule, status = "FAILED", failureReason = "synthetic failure" }));

        await PollAndCheckAsync(t, refused, TransferStatus.Failed, "TRANSFER_FAILED",
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FAILED mark for a MIM job that failed was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_listing_none_of_the_requested_series_fails_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        AnswerHistory("J-C", t, refused, HttpStatusCode.OK, CopyHistory("J-C", "8.8"));

        await PollAndCheckAsync(t, refused, TransferStatus.Failed, "TRANSFER_FAILED",
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FAILED mark for a job history that lists none of the requested series was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stalled_transfer_fails_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-S");
        await StallAsync(t);
        AnswerHistory("J-S", t, refused, HttpStatusCode.OK, JsonSerializer.Serialize(new { jobId = "J-S", ruleName = Rule, status = "RUNNING" }));

        await PollAndCheckAsync(t, refused, TransferStatus.Failed, "TRANSFER_STALLED",
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FAILED mark for a MIM job past the stall limit was not recorded on it.");
    }

    // Issue #41: a warned copy's refused finish is logged like the other poll-pass marks.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_listing_some_of_the_requested_series_finishes_with_a_warning_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var (request, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        AnswerHistory("J-C", t, refused, HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        var refusal = $"Job {job}: transfer {t} was no longer in flight under this claim; the FINISHED mark for a job history that lists only some of the requested series was not recorded on it.";

        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        var audit = await AuditDetailsAsync(t, "COPY_SERIES_UNLISTED");
        var (_, message) = await RequestAsync(request);
        if (refused)
            Assert.Multiple(
                () => Assert.Equal(TransferStatus.Submitted, rec.Status),
                () => Assert.Null(rec.FailureReason),
                () => Assert.Equal("", audit),
                () => Assert.Null(message),
                () => Assert.Equal(new[] { refusal }, Warnings));
        else
            Assert.Multiple(
                () => Assert.Equal(TransferStatus.Finished, rec.Status),
                () => Assert.NotNull(rec.FailureReason),   // the warning: the warned-copy signal
                () => Assert.Equal(rec.FailureReason, audit),
                () => Assert.NotNull(message),
                // The applied finish logs its own warning ("copy transfer ... finished; ..."), never the refusal.
                () => Assert.Equal(new[] { $"Job {job}: copy transfer {t} finished; {rec.FailureReason}" }, Warnings));
    }

    // Issue #42: the three settling updates of the reconciliation pass and the submit pass's revert, applied and refused.

    /// <summary>
    /// Runs one reconciliation pass and checks its outcome. When <paramref name="refused"/>, the row passes to another claim
    /// once the pass has read its list of UNKNOWN transfers. Applied: the transfer is <paramref name="applied"/>, the
    /// <paramref name="auditType"/> event was written, and nothing was logged. Refused: the transfer is still UNKNOWN with no
    /// reason and no <paramref name="auditType"/> event, and the only warning is <paramref name="warning"/>.
    /// </summary>
    private async Task ReconcileAndCheckAsync(long t, bool refused, string applied, string auditType, string warning)
    {
        var taken = false;
        if (refused)
            _mim.BeforeRecentActivity = () =>
            {
                if (taken) return;
                TakeClaim(t);
                taken = true;
            };

        await Engine().ReconcileUnknownAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        var audit = await AuditDetailsAsync(t, auditType);
        if (refused)
            Assert.Multiple(
                () => Assert.True(taken, "the claim was never taken"),
                () => Assert.Equal(TransferStatus.Unknown, rec.Status),
                () => Assert.Null(rec.FailureReason),
                () => Assert.Equal("", audit),
                () => Assert.Equal(new[] { warning }, Warnings));
        else
            Assert.Multiple(
                () => Assert.Equal(applied, rec.Status),
                () => Assert.NotEqual("", audit),
                () => Assert.Empty(Warnings));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_transfer_held_past_the_stall_limit_fails_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 300);
        _mim.RecentActivity["RUNNING"] = new[] { History("J-P", "RUNNING", withSeries: false, minutesAgo: 299) };

        await ReconcileAndCheckAsync(t, refused, TransferStatus.Failed, "TRANSFER_FAILED",
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FAILED mark for a transfer held for unattributed MIM jobs was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_transfer_due_for_resubmission_is_requeued_or_its_refused_requeue_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15, attempts: 1);

        await ReconcileAndCheckAsync(t, refused, TransferStatus.Pending, "RESUBMIT",
            $"Job {job}: transfer {t} was no longer UNKNOWN under this claim; the resubmission after no MIM job was found was not scheduled.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_transfer_out_of_attempts_fails_or_its_refused_mark_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15, attempts: 3); // MaxSubmitAttempts is 3 by default

        await ReconcileAndCheckAsync(t, refused, TransferStatus.Failed, "TRANSFER_FAILED",
            $"Job {job}: transfer {t} was no longer in flight under this claim; the FAILED mark for a transfer out of submit attempts was not recorded on it.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_submission_not_sent_goes_back_to_pending_or_its_refused_revert_is_logged(bool refused)
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () =>
        {
            if (refused) TakeClaim(t); // while the POST is in flight, the row passes to another claim
            return (HttpStatusCode.Unauthorized, "");
        };

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        if (refused)
            Assert.Multiple(
                () => Assert.Equal(TransferStatus.Unknown, rec.Status),
                () => Assert.Equal(1, rec.Attempts),   // the attempt was not given back
                () => Assert.Null(rec.FailureReason),
                () => Assert.Equal(new[] { $"Job {job}: transfer {t} was no longer UNKNOWN under this claim; the return to PENDING after a submission that was not sent (HTTP_401) was not recorded on it." }, Warnings));
        else
            Assert.Multiple(
                () => Assert.Equal(TransferStatus.Pending, rec.Status),
                () => Assert.Equal(0, rec.Attempts),
                () => Assert.Empty(Warnings));
    }

    [Fact]
    public async Task A_failed_audit_leaves_a_transfer_with_a_job_id_conflict_failed_and_it_is_not_sent_again()
    {
        var job = await _db.SeedJobAsync();
        await SubmittedTransferAsync(job, "J-DUP");
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () => (HttpStatusCode.OK, "{\"acknowledged\":true,\"jobIds\":[\"J-DUP\"]}");
        await FailAuditAsync("MIM_JOB_ID_CONFLICT");
        var engine = Engine();

        var error = await Record.ExceptionAsync(() => engine.SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None));

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Contains("J-DUP", rec.FailureReason);
        Assert.Equal("", await AuditDetailsAsync(t, "MIM_JOB_ID_CONFLICT"));
        Assert.Contains("injected failure", error?.Message);

        await AllowAuditAsync();
        await AgeSubmissionAsync(t);
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        await engine.SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        Assert.Equal(1, _mim.PostCount);
        Assert.Equal(TransferStatus.Failed, (await _db.GetTransferAsync(t)).Status);
    }

    [Fact]
    public async Task An_adoption_of_a_job_id_another_transfer_tracks_writes_nothing_and_the_transfer_can_then_be_failed()
    {
        var job = await _db.SeedJobAsync();
        await SubmittedTransferAsync(job, "J-DUP");
        var t = await _db.SeedTransferAsync(job, TransferStatus.Unknown);
        var repo = _db.CreateRepository();

        var conflict = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            repo.MarkReconciledWithAuditAsync(job, t, null, "J-DUP", null, "synthetic adoption", CancellationToken.None));

        Assert.Contains(conflict.Number, new[] { 2601, 2627 }); // what the engine turns into MIM_JOB_ID_CONFLICT
        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Unknown, rec.Status);
        Assert.Null(rec.MimJobId);
        Assert.Equal("", await AuditDetailsAsync(t, "RECONCILED"));

        Assert.True(await repo.FailConflictingTransferThenAuditAsync(job, t, null, "synthetic conflict", CancellationToken.None));

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Equal("synthetic conflict", rec.FailureReason);
        Assert.Equal("synthetic conflict", await AuditDetailsAsync(t, "MIM_JOB_ID_CONFLICT"));
    }

    [Fact]
    public async Task A_conflict_mark_under_another_claim_is_refused_and_writes_nothing()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Unknown);
        TakeClaim(t);

        var marked = await _db.CreateRepository().FailConflictingTransferThenAuditAsync(job, t, Guid.NewGuid(), "synthetic conflict", CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.False(marked);
        Assert.Equal(TransferStatus.Unknown, rec.Status);
        Assert.Null(rec.FailureReason);
        Assert.Equal("", await AuditDetailsAsync(t, "MIM_JOB_ID_CONFLICT"));
    }

    [Fact]
    public async Task A_job_id_conflict_whose_mark_is_refused_is_logged_as_a_warning_and_writes_nothing()
    {
        var job = await _db.SeedJobAsync();
        await SubmittedTransferAsync(job, "J-DUP");
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () => (HttpStatusCode.OK, "{\"acknowledged\":true,\"jobIds\":[\"J-DUP\"]}");
        // The claim must still hold when the SUBMITTED mark hits the unique index, and be gone when the FAILED mark is
        // written. No MIM call sits between the two, so the row passes to another claim at the moment the engine's own
        // connection (told apart by its application name) is about to send the FAILED mark.
        var tag = "ConflictTest-" + Guid.NewGuid().ToString("N");
        var engineRepo = new Repository(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MimVna"] = new SqlConnectionStringBuilder(_db.ConnectionString) { ApplicationName = tag }.ConnectionString
        }).Build());
        using var hook = SqlCommandHook.OnBefore(tag, sql => sql.Contains("'MIM_JOB_ID_CONFLICT'"), () => TakeClaim(t));

        await Engine(repo: engineRepo).SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        Assert.True(hook.Fired, "the diagnostic hook never fired; the claim was not taken between the two marks");
        var rec = await _db.GetTransferRecordAsync(t);
        var audit = await AuditDetailsAsync(t, "MIM_JOB_ID_CONFLICT");
        Assert.Multiple(
            () => Assert.Equal(TransferStatus.Unknown, rec.Status),
            () => Assert.Null(rec.FailureReason),
            () => Assert.Equal("", audit),
            () => Assert.Equal(new[] { $"Job {job}: transfer {t} was no longer in flight under this claim; the conflict on MIM job J-DUP was not recorded on it." }, Warnings),
            () => Assert.Empty(_log.At(LogLevel.Error)));   // the error line says the transfer was failed, which did not happen
    }

    // RECONCILED: the adoption and its audit event are written together.

    [Fact]
    public async Task A_failed_audit_leaves_an_adoptable_transfer_unknown_and_the_next_pass_adopts_it()
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15);
        _mim.RecentActivity["FINISHED"] = new[] { History("J-A", "FINISHED", true) };
        await FailAuditAsync("RECONCILED");
        var engine = Engine();

        await engine.ReconcileUnknownAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Unknown, rec.Status);
        Assert.Null(rec.MimJobId);

        await AllowAuditAsync();
        await engine.ReconcileUnknownAsync(CancellationToken.None);

        rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, rec.Status);
        Assert.Equal("J-A", rec.MimJobId);
        Assert.Equal("Adopted MIM job(s) J-A after an uncertain submission.", await AuditDetailsAsync(t, "RECONCILED"));
        Assert.Equal(0, _mim.PostCount);
    }

    [Fact]
    public async Task An_adoption_whose_mark_is_refused_writes_no_audit_event()
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15);
        _mim.RecentActivity["FINISHED"] = new[] { History("J-A", "FINISHED", true) };
        var taken = false;
        _mim.BeforeRecentActivity = () =>
        {
            if (taken) return;
            TakeClaim(t); // after the pass read its list of UNKNOWN transfers, the row passes to another claim
            taken = true;
        };

        await Engine().ReconcileUnknownAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.True(taken);
        Assert.Equal(TransferStatus.Unknown, rec.Status);
        Assert.Null(rec.MimJobId);
        Assert.Equal("", await AuditDetailsAsync(t, "RECONCILED"));
        Assert.Equal(new[] { $"Job {job}: transfer {t} was no longer UNKNOWN under this claim; MIM job J-A was not recorded on it." }, Warnings);
    }

    // JOB_CANCELLED: the cancellation and its audit event are written together, one job at a time.

    [Fact]
    public async Task A_failed_audit_leaves_a_job_to_cancel_active_and_the_next_pass_cancels_it()
    {
        var job = await _db.SeedJobAsync(cancelRequested: true);
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        var request = await RequestWithStatusAsync(job, "R-P", RequestStatus.Pending);
        await FailAuditAsync("JOB_CANCELLED");
        var engine = Engine();

        var error = await Record.ExceptionAsync(() => engine.ApplyCancellationsAsync(CancellationToken.None));

        Assert.Equal(JobStatus.Validated, (await _db.GetJobAsync(job)).Status);
        Assert.Equal(TransferStatus.Pending, (await _db.GetTransferAsync(t)).Status);
        Assert.Equal((RequestStatus.Pending, null), await RequestAsync(request));
        Assert.Null(error);

        await AllowAuditAsync();
        await engine.ApplyCancellationsAsync(CancellationToken.None);

        Assert.Equal(JobStatus.Cancelled, (await _db.GetJobAsync(job)).Status);
        Assert.Equal(TransferStatus.Cancelled, (await _db.GetTransferAsync(t)).Status);
        Assert.Equal((RequestStatus.Cancelled, "Job cancelled."), await RequestAsync(request));
        Assert.Equal("JOB_CANCELLED:" + CancelledDetail, await JobAuditAsync(job));
    }

    [Fact]
    public async Task A_job_whose_cancellation_fails_does_not_stop_the_next_job_being_cancelled()
    {
        var first = await _db.SeedJobAsync(cancelRequested: true);
        var second = await _db.SeedJobAsync(cancelRequested: true);
        await FailAuditAsync("JOB_CANCELLED", first);

        var error = await Record.ExceptionAsync(() => Engine().ApplyCancellationsAsync(CancellationToken.None));

        Assert.Equal(JobStatus.Cancelled, (await _db.GetJobAsync(second)).Status);
        Assert.Equal("JOB_CANCELLED:" + CancelledDetail, await JobAuditAsync(second));
        Assert.Equal(JobStatus.Validated, (await _db.GetJobAsync(first)).Status);
        Assert.Null(error);
    }

    [Fact]
    public async Task A_job_whose_cancellation_failed_is_not_closed_as_completed_and_is_cancelled_on_the_next_pass()
    {
        // Every request is already terminal, so without the cancel request the close pass would complete the job.
        var job = await _db.SeedJobAsync(cancelRequested: true);
        await RequestWithStatusAsync(job, "R-1", RequestStatus.Completed);
        await FailAuditAsync("JOB_CANCELLED");
        var engine = Engine();

        await engine.ApplyCancellationsAsync(CancellationToken.None);
        await engine.CloseJobsAsync(CancellationToken.None);

        Assert.Equal(JobStatus.Validated, (await _db.GetJobAsync(job)).Status);
        Assert.Equal("", await JobAuditAsync(job));

        await AllowAuditAsync();
        await engine.ApplyCancellationsAsync(CancellationToken.None);
        await engine.CloseJobsAsync(CancellationToken.None);

        Assert.Equal(JobStatus.Cancelled, (await _db.GetJobAsync(job)).Status);
        Assert.Equal("JOB_CANCELLED:" + CancelledDetail, await JobAuditAsync(job));
    }

    // JOB_COMPLETED and JOB_COMPLETED_WITH_ISSUES: the close and its audit event are written together, one job at a time.

    [Fact]
    public async Task A_failed_audit_leaves_a_finished_job_open_and_the_next_pass_closes_it()
    {
        var job = await _db.SeedJobAsync();
        await RequestWithStatusAsync(job, "R-1", RequestStatus.Completed);
        await FailAuditAsync("JOB_COMPLETED");
        var engine = Engine();

        var error = await Record.ExceptionAsync(() => engine.CloseJobsAsync(CancellationToken.None));

        var rec = await _db.GetJobAsync(job);
        Assert.Equal(JobStatus.Validated, rec.Status);
        Assert.Null(rec.CompletedAt);
        Assert.Null(error);

        await AllowAuditAsync();
        await engine.CloseJobsAsync(CancellationToken.None);

        rec = await _db.GetJobAsync(job);
        Assert.Equal(JobStatus.Completed, rec.Status);
        Assert.NotNull(rec.CompletedAt);
        Assert.Equal("JOB_COMPLETED:COMPLETED=1", await JobAuditAsync(job));
    }

    [Fact]
    public async Task A_job_whose_close_fails_does_not_stop_the_next_job_closing()
    {
        var first = await _db.SeedJobAsync();
        var second = await _db.SeedJobAsync();
        await RequestWithStatusAsync(first, "R-1", RequestStatus.Completed);
        await RequestWithStatusAsync(second, "R-1", RequestStatus.Failed);
        await FailAuditAsync("JOB_COMPLETED", first);

        var error = await Record.ExceptionAsync(() => Engine().CloseJobsAsync(CancellationToken.None));

        Assert.Equal(JobStatus.CompletedWithIssues, (await _db.GetJobAsync(second)).Status);
        Assert.Equal("JOB_COMPLETED_WITH_ISSUES:FAILED=1", await JobAuditAsync(second));
        Assert.Equal(JobStatus.Validated, (await _db.GetJobAsync(first)).Status);
        Assert.Null(error);
    }

    // Job status guards: a close or a cancellation decided on a stale job record does not overwrite what the row has become.
    // A pass reads its list of jobs once, so the test changes the second job (with a trigger) while the first is written.

    [Fact]
    public async Task A_cancel_request_that_arrives_while_jobs_are_closing_wins_over_the_close()
    {
        var first = await _db.SeedJobAsync();
        var second = await _db.SeedJobAsync();
        await RequestWithStatusAsync(first, "R-1", RequestStatus.Completed);
        await RequestWithStatusAsync(second, "R-1", RequestStatus.Completed);
        // NOCOUNT: the trigger's own update must not add to the row count the repository checks.
        await _db.ExecAsync($@"CREATE TRIGGER mvr.TestCancelDuringClose ON mvr.Job AFTER UPDATE AS
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted WHERE JobId = {first} AND Status = 'COMPLETED')
                UPDATE mvr.Job SET CancelRequested = 1 WHERE JobId = {second} AND CancelRequested = 0;");
        var engine = Engine();

        await engine.CloseJobsAsync(CancellationToken.None);

        Assert.Equal(JobStatus.Completed, (await _db.GetJobAsync(first)).Status);
        var rec = await _db.GetJobAsync(second);
        var audit = await JobAuditAsync(second);
        var warnings = Warnings;
        Assert.Multiple(
            () => Assert.True(rec.CancelRequested),
            () => Assert.Equal(JobStatus.Validated, rec.Status),
            () => Assert.Null(rec.CompletedAt),
            () => Assert.Equal("", audit),
            () => Assert.Equal(new[] { $"Job {second} was no longer active, or got a cancel request, while it was being closed; it was not closed as {JobStatus.Completed}." }, warnings));

        await engine.ApplyCancellationsAsync(CancellationToken.None);

        rec = await _db.GetJobAsync(second);
        audit = await JobAuditAsync(second);
        Assert.Multiple(
            () => Assert.Equal(JobStatus.Cancelled, rec.Status),
            () => Assert.Equal("JOB_CANCELLED:" + CancelledDetail, audit));
    }

    [Fact]
    public async Task A_job_closed_by_another_writer_while_jobs_are_being_cancelled_is_not_cancelled()
    {
        var first = await _db.SeedJobAsync(cancelRequested: true);
        var second = await _db.SeedJobAsync(cancelRequested: true);
        var t = await _db.SeedTransferAsync(second, TransferStatus.Pending);
        var closedAt = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        await _db.ExecAsync($@"CREATE TRIGGER mvr.TestCloseDuringCancel ON mvr.Job AFTER UPDATE AS
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM inserted WHERE JobId = {first} AND Status = 'CANCELLED')
                UPDATE mvr.Job SET Status = 'COMPLETED', CompletedAt = '2026-01-05T12:00:00+00:00' WHERE JobId = {second} AND Status = 'VALIDATED';");

        await Engine().ApplyCancellationsAsync(CancellationToken.None);

        Assert.Equal(JobStatus.Cancelled, (await _db.GetJobAsync(first)).Status);
        var rec = await _db.GetJobAsync(second);
        var transferStatus = (await _db.GetTransferAsync(t)).Status;
        var audit = await JobAuditAsync(second);
        Assert.Multiple(
            () => Assert.Equal(JobStatus.Completed, rec.Status),
            () => Assert.Equal(closedAt, rec.CompletedAt),
            () => Assert.Equal(TransferStatus.Pending, transferStatus),
            () => Assert.Equal("", audit),
            () => Assert.Equal(new[]
            {
                $"Job {first} cancelled.",
                $"Job {second} was no longer active when its cancellation was applied; nothing was changed."
            }, Warnings));
    }

    [Fact]
    public async Task A_failed_request_keeps_the_warning_from_its_finished_copy()
    {
        var job = await _db.SeedJobAsync();
        var (request, _) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        var failed = await _db.SeedTransferAsync(job, TransferStatus.Failed, "COPY");
        await _db.ExecAsync("UPDATE mvr.Transfer SET FailureReason = N'HTTP_400' WHERE TransferId = @failed", new { failed });
        await SeriesForCopyAsync(request, failed, "9.3");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);
        await engine.CloseRequestsAsync(CancellationToken.None);

        var (status, message) = await RequestAsync(request);
        Assert.Equal(RequestStatus.Failed, status);
        Assert.StartsWith("1 of 2 copy transfers failed: HTTP_400", message);
        Assert.Contains("lists 1 of 2 series", message);
    }

    /// <summary>Issue #17: a failed copy without a FailureReason is named in the lead, not shown as an empty part.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task A_failed_copy_without_a_reason_reads_no_reason_recorded(string? reason)
    {
        var job = await _db.SeedJobAsync();
        var request = await CopyingRequestAsync(job, "R-1");
        foreach (var (suffix, why) in new[] { ("9.1", "HTTP_400"), ("9.2", reason) })
        {
            var failed = await _db.SeedTransferAsync(job, TransferStatus.Failed, "COPY");
            await _db.ExecAsync("UPDATE mvr.Transfer SET FailureReason = @why WHERE TransferId = @failed", new { why, failed });
            await SeriesForCopyAsync(request, failed, suffix);
        }

        await Engine().CloseRequestsAsync(CancellationToken.None);

        var (status, message) = await RequestAsync(request);
        Assert.Equal(RequestStatus.Failed, status);
        var reasons = message!["2 of 2 copy transfers failed: ".Length..].Split(" | ");
        Assert.Equal(new[] { "HTTP_400", "no reason recorded" }, reasons.Order());
    }

    [Fact]
    public async Task Stored_series_short_of_the_expected_count_still_warn()
    {
        var job = await _db.SeedJobAsync();
        var (_, t) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        await _db.ExecAsync("UPDATE mvr.Transfer SET ExpectedSeriesCount = 3 WHERE TransferId = @t", new { t });
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1", "9.2"));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Finished, rec.Status);
        Assert.Contains("lists 2 of 3 series", rec.FailureReason);
        Assert.Contains("1 unknown modality", rec.FailureReason);
    }

    [Fact]
    public async Task A_copy_without_stored_series_falls_back_to_the_expected_count()
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-C");
        await _db.ExecAsync("UPDATE mvr.Transfer SET Kind = 'COPY', ExpectedSeriesCount = 2 WHERE TransferId = @t", new { t });
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Equal("MIM finished but matched only 1 of 2 series in the staging list.", rec.FailureReason);
    }

    [Fact]
    public async Task A_copy_without_stored_series_that_lists_the_expected_count_finishes_cleanly()
    {
        var job = await _db.SeedJobAsync();
        var t = await SubmittedTransferAsync(job, "J-C");
        await _db.ExecAsync("UPDATE mvr.Transfer SET Kind = 'COPY', ExpectedSeriesCount = 2 WHERE TransferId = @t", new { t });
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1", "9.2"));

        await Engine().PollSubmittedAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Finished, rec.Status);
        Assert.True(string.IsNullOrEmpty(rec.FailureReason), rec.FailureReason);
    }

    // Issue #5: selection queues each series of a job once -------------------------------------

    private static readonly DateTime Ref = new(2016, 2, 1);

    /// <summary>Seeds a job that selects every matching study, with a staging list and a destination to copy between.</summary>
    private async Task<long> SelectingJobAsync()
    {
        var job = await _db.SeedJobAsync();
        await _db.ExecAsync(@"UPDATE mvr.Job SET SelectionRule = 'ALL_MATCHES',
            StagingListJson = N'{""type"":""RPL"",""patientListName"":""LIST""}', DestinationJson = N'{""type"":""RPL"",""patientListName"":""DST""}'
            WHERE JobId = @job", new { job });
        return job;
    }

    /// <summary>Seeds a PENDING request (synthetic MRN) whose window is the reference date plus or minus two days.</summary>
    private async Task<long> PendingRequestAsync(long jobId, string requestId, int line, DateTime reference) =>
        await _db.ScalarAsync<long>(@"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
            OUTPUT INSERTED.RequestPk VALUES (@jobId, @requestId, @line, 'SYNTH0001', @reference, @start, @end, 'PENDING')",
            new { jobId, requestId, line, reference, start = reference.AddDays(-2), end = reference.AddDays(2) });

    /// <summary>Seeds a RETRIEVE transfer in the given status that serves the given requests.</summary>
    private async Task<long> RetrievalAsync(long jobId, string status, params long[] requests)
    {
        var t = await _db.SeedTransferAsync(jobId, status);
        foreach (var request in requests)
            await _db.ExecAsync("INSERT INTO mvr.RequestRetrieval (RequestPk, TransferId) VALUES (@request, @t)", new { request, t });
        return t;
    }

    /// <summary>Stores a retrieved MR series of the synthetic patient (by suffix). Series with the same study date form one study.</summary>
    private Task RetrievedAsync(long retrieval, string suffix, DateTime studyDate, string patientId = "SYNTH0001") => _db.ExecAsync(
        @"INSERT INTO mvr.RetrievedSeries (TransferId, SeriesInstanceUid, StudyInstanceUid, StudyDate, Modality, PatientId)
          VALUES (@retrieval, @uid, @study, @studyDate, 'MR', @patientId)",
        new { retrieval, uid = Uid(suffix), study = Uid("7." + studyDate.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)), studyDate, patientId });

    /// <summary>The job's COPY transfers, oldest first.</summary>
    private Task<List<(long TransferId, long? RequestPk, string Status, int? Expected, string Payload)>> CopiesAsync(long jobId) =>
        _db.RowsAsync<(long, long?, string, int?, string)>(
            "SELECT TransferId, RequestPk, Status, ExpectedSeriesCount, PayloadJson FROM mvr.Transfer WHERE JobId = @jobId AND Kind = 'COPY' ORDER BY TransferId",
            new { jobId });

    /// <summary>The series a request selected and the COPY transfer each points at, as "suffix>transferId" in UID order.</summary>
    private async Task<string[]> SelectedSeriesAsync(long request) =>
        (await _db.RowsAsync<(string Uid, long? Copy)>(
            "SELECT SeriesInstanceUid, CopyTransferId FROM mvr.RequestSeries WHERE RequestPk = @request AND Selected = 1 ORDER BY SeriesInstanceUid",
            new { request }))
        .Select(r => $"{r.Uid[Uid("").Length..]}>{r.Copy}").ToArray();

    private async Task<(string Status, int? Selected)> SelectionAsync(long request) =>
        await _db.ScalarRowAsync<(string, int?)>("SELECT Status, SelectedSeriesCount FROM mvr.Request WHERE RequestPk = @request", new { request });

    /// <summary>The series UIDs (as suffixes) a copy's stored POST body asks MIM for, in the order sent.</summary>
    private static string[] PayloadSeries(string payloadJson)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        return doc.RootElement.GetProperty("seriesToMove").GetProperty("seriesFilter").GetProperty("filters").EnumerateArray()
            .Select(f => f.GetProperty("value").GetString()![Uid("").Length..]).ToArray();
    }

    [Fact]
    public async Task Two_requests_that_select_the_same_series_share_one_copy()
    {
        var job = await SelectingJobAsync();
        var a = await PendingRequestAsync(job, "R-A", 2, Ref);
        var b = await PendingRequestAsync(job, "R-B", 3, Ref.AddDays(1));
        var retrieval = await RetrievalAsync(job, TransferStatus.Finished, a, b);
        await RetrievedAsync(retrieval, "9.1", Ref);
        await RetrievedAsync(retrieval, "9.2", Ref);

        await Engine().RunSelectionAsync(CancellationToken.None);

        // The first request queues the copy; the second selects the same series and points at that copy.
        var copy = Assert.Single(await CopiesAsync(job));
        Assert.Equal((a, TransferStatus.Pending, 2), (copy.RequestPk, copy.Status, copy.Expected));
        Assert.Equal(new[] { "9.1", "9.2" }, PayloadSeries(copy.Payload).Order());
        foreach (var request in new[] { a, b })
        {
            Assert.Equal((RequestStatus.Copying, 2), await SelectionAsync(request));
            Assert.Equal(new[] { $"9.1>{copy.TransferId}", $"9.2>{copy.TransferId}" }, await SelectedSeriesAsync(request));
        }
    }

    [Fact]
    public async Task A_request_queues_only_the_series_another_request_has_not_queued()
    {
        // Three studies two days apart: request A's window holds the first two, request B's the last two.
        var job = await SelectingJobAsync();
        var a = await PendingRequestAsync(job, "R-A", 2, Ref);
        var b = await PendingRequestAsync(job, "R-B", 3, Ref.AddDays(4));
        var retrieval = await RetrievalAsync(job, TransferStatus.Finished, a, b);
        await RetrievedAsync(retrieval, "9.1", Ref);
        await RetrievedAsync(retrieval, "9.2", Ref.AddDays(2));
        await RetrievedAsync(retrieval, "9.3", Ref.AddDays(4));

        await Engine().RunSelectionAsync(CancellationToken.None);

        var copies = await CopiesAsync(job);
        Assert.Equal(2, copies.Count);
        var (first, second) = (copies[0], copies[1]);
        Assert.Equal((a, 2), (first.RequestPk, first.Expected));
        Assert.Equal(new[] { "9.1", "9.2" }, PayloadSeries(first.Payload).Order());
        Assert.Equal((b, 1), (second.RequestPk, second.Expected));
        Assert.Equal(new[] { "9.3" }, PayloadSeries(second.Payload));
        Assert.Equal(new[] { $"9.1>{first.TransferId}", $"9.2>{first.TransferId}" }, await SelectedSeriesAsync(a));
        Assert.Equal(new[] { $"9.2>{first.TransferId}", $"9.3>{second.TransferId}" }, await SelectedSeriesAsync(b));
        Assert.Equal((RequestStatus.Copying, 2), await SelectionAsync(b));
    }

    [Theory]
    [InlineData(TransferStatus.Failed)]
    [InlineData(TransferStatus.Cancelled)]
    public async Task A_series_whose_earlier_copy_failed_or_was_cancelled_is_queued_again(string earlierStatus)
    {
        var job = await SelectingJobAsync();
        var earlier = await CopyingRequestAsync(job, "R-EARLIER");
        var dead = await _db.SeedTransferAsync(job, earlierStatus, "COPY");
        await SeriesForCopyAsync(earlier, dead, "9.1");
        var b = await PendingRequestAsync(job, "R-B", 3, Ref);
        var retrieval = await RetrievalAsync(job, TransferStatus.Finished, b);
        await RetrievedAsync(retrieval, "9.1", Ref);

        await Engine().RunSelectionAsync(CancellationToken.None);

        var fresh = Assert.Single(await CopiesAsync(job), c => c.TransferId != dead);
        Assert.Equal((b, TransferStatus.Pending, 1), (fresh.RequestPk, fresh.Status, fresh.Expected));
        Assert.Equal(new[] { $"9.1>{fresh.TransferId}" }, await SelectedSeriesAsync(b));
    }

    [Fact]
    public async Task Selected_series_are_split_into_copies_of_the_configured_size()
    {
        var job = await SelectingJobAsync();
        var a = await PendingRequestAsync(job, "R-A", 2, Ref);
        var retrieval = await RetrievalAsync(job, TransferStatus.Finished, a);
        foreach (var suffix in new[] { "9.1", "9.2", "9.3", "9.4", "9.5" }) await RetrievedAsync(retrieval, suffix, Ref);

        await Engine(new ServiceOptions { MaxSeriesPerCopyRequest = 2 }).RunSelectionAsync(CancellationToken.None);

        // Each copy expects exactly the series its POST body names, and every selected series points at the copy that names it.
        var copies = await CopiesAsync(job);
        Assert.Equal(new int?[] { 2, 2, 1 }, copies.Select(c => c.Expected));
        Assert.All(copies, c => Assert.Equal(c.Expected, PayloadSeries(c.Payload).Length));
        Assert.Equal(new[] { "9.1", "9.2", "9.3", "9.4", "9.5" }, copies.SelectMany(c => PayloadSeries(c.Payload)).Order());
        var pointers = copies.SelectMany(c => PayloadSeries(c.Payload).Select(s => $"{s}>{c.TransferId}")).Order().ToArray();
        Assert.Equal(pointers, await SelectedSeriesAsync(a));
        Assert.Equal((RequestStatus.Copying, 5), await SelectionAsync(a));
    }

    [Fact]
    public async Task A_copy_is_sent_from_the_jobs_staging_list_to_its_destination()
    {
        var job = await SelectingJobAsync();
        var a = await PendingRequestAsync(job, "R-A", 2, Ref);
        await RetrievedAsync(await RetrievalAsync(job, TransferStatus.Finished, a), "9.1", Ref);

        await Engine().RunSelectionAsync(CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(await CopiesAsync(job)).Payload);
        Assert.Equal("LIST", body.RootElement.GetProperty("seriesToMove").GetProperty("dataLocationIdentifier").GetProperty("patientListName").GetString());
        Assert.Equal("DST", body.RootElement.GetProperty("destination").GetProperty("patientListName").GetString());
        Assert.Equal("COPY", body.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_request_waits_until_every_one_of_its_retrievals_has_ended()
    {
        var job = await SelectingJobAsync();
        var a = await PendingRequestAsync(job, "R-A", 2, Ref);
        await RetrievedAsync(await RetrievalAsync(job, TransferStatus.Finished, a), "9.1", Ref);
        await RetrievalAsync(job, TransferStatus.Submitted, a);

        await Engine().RunSelectionAsync(CancellationToken.None);

        Assert.Equal((RequestStatus.Pending, (int?)null), await SelectionAsync(a));
        Assert.Empty(await CopiesAsync(job));
    }

    [Fact]
    public async Task A_request_with_a_failed_retrieval_fails_and_queues_no_copy()
    {
        var job = await SelectingJobAsync();
        var a = await PendingRequestAsync(job, "R-A", 2, Ref);
        await RetrievedAsync(await RetrievalAsync(job, TransferStatus.Finished, a), "9.1", Ref);
        var failed = await RetrievalAsync(job, TransferStatus.Failed, a);
        await _db.ExecAsync("UPDATE mvr.Transfer SET FailureReason = N'FAILED: synthetic reason' WHERE TransferId = @failed", new { failed });

        await Engine().RunSelectionAsync(CancellationToken.None);

        Assert.Equal((RequestStatus.Failed, "VNA retrieval failed: FAILED: synthetic reason"), await RequestAsync(a));
        Assert.Empty(await CopiesAsync(job));
        Assert.Empty(await SelectedSeriesAsync(a));
    }

    [Fact]
    public async Task A_request_held_for_review_points_none_of_its_series_at_another_requests_copy()
    {
        // Series 9.1 is in both windows. Request B's window also holds a series with another Patient ID, so B is held for review.
        var job = await SelectingJobAsync();
        var a = await PendingRequestAsync(job, "R-A", 2, Ref);
        var b = await PendingRequestAsync(job, "R-B", 3, Ref.AddDays(4));
        var retrieval = await RetrievalAsync(job, TransferStatus.Finished, a, b);
        await RetrievedAsync(retrieval, "9.1", Ref.AddDays(2));
        await RetrievedAsync(retrieval, "9.9", Ref.AddDays(5), patientId: "SYNTH0002");

        await Engine().RunSelectionAsync(CancellationToken.None);

        var copy = Assert.Single(await CopiesAsync(job));
        Assert.Equal((a, 1), (copy.RequestPk, copy.Expected));
        Assert.Equal(new[] { $"9.1>{copy.TransferId}" }, await SelectedSeriesAsync(a));
        Assert.Equal((RequestStatus.Review, 0), await SelectionAsync(b));
        // B's decisions are stored, none selected and none pointing at a copy, although 9.1 is queued for request A.
        Assert.Equal(new[] { "9.1|HELD_PATIENT_ID_MISMATCH|False|", "9.9|PATIENT_ID_MISMATCH|False|" },
            (await _db.RowsAsync<(string Uid, string Reason, bool Selected, long? Copy)>(
                "SELECT SeriesInstanceUid, Reason, Selected, CopyTransferId FROM mvr.RequestSeries WHERE RequestPk = @b ORDER BY SeriesInstanceUid", new { b }))
            .Select(r => $"{r.Uid[Uid("").Length..]}|{r.Reason}|{r.Selected}|{r.Copy}"));
    }

    // Issue #48: a request update applies only while the request has the status the pass read ---

    /// <summary>Sets a request to CANCELLED, as a cancellation by another writer would. Synchronous: it runs inside a SQL command hook.</summary>
    private void CancelRequestNow(long request)
    {
        using var cn = new Microsoft.Data.SqlClient.SqlConnection(_db.ConnectionString);
        cn.Open();
        using var cmd = new Microsoft.Data.SqlClient.SqlCommand(
            $"UPDATE mvr.Request SET Status = 'CANCELLED', Message = N'Job cancelled.' WHERE RequestPk = {request}", cn);
        Assert.Equal(1, cmd.ExecuteNonQuery());
    }

    [Theory]
    [InlineData("retrieval failed", false)]
    [InlineData("retrieval failed", true)]
    [InlineData("retrieval cancelled", false)]
    [InlineData("retrieval cancelled", true)]
    [InlineData("selection", false)]
    [InlineData("selection", true)]
    [InlineData("copies finished", false)]
    [InlineData("copies finished", true)]
    [InlineData("copy failed", false)]
    [InlineData("copy failed", true)]
    public async Task A_request_update_applies_only_while_the_request_has_the_status_the_pass_read_or_its_refusal_is_logged(
        string scenario, bool refused)
    {
        var job = await SelectingJobAsync();
        long request;
        bool selection = false, copying = false;
        string expected, warning;
        switch (scenario)
        {
            case "retrieval failed":
                request = await PendingRequestAsync(job, "R-A", 2, Ref);
                await RetrievalAsync(job, TransferStatus.Failed, request);
                expected = RequestStatus.Failed;
                warning = $"Job {job} request R-A was no longer PENDING; its FAILED mark after a failed retrieval was not recorded.";
                break;
            case "retrieval cancelled":
                request = await PendingRequestAsync(job, "R-A", 2, Ref);
                await RetrievalAsync(job, TransferStatus.Cancelled, request);
                expected = RequestStatus.Cancelled;
                warning = $"Job {job} request R-A was no longer PENDING; its CANCELLED mark after a cancelled retrieval was not recorded.";
                break;
            case "selection":
                request = await PendingRequestAsync(job, "R-A", 2, Ref);
                await RetrievedAsync(await RetrievalAsync(job, TransferStatus.Finished, request), "9.1", Ref);
                selection = true;
                expected = RequestStatus.Copying;
                warning = $"Job {job} request R-A was no longer PENDING; its selection (COPYING) was not recorded and no copy was queued.";
                break;
            case "copies finished":
            case "copy failed":
                request = await CopyingRequestAsync(job, "R-A");
                var finished = scenario == "copies finished";
                await SeriesForCopyAsync(request,
                    await _db.SeedTransferAsync(job, finished ? TransferStatus.Finished : TransferStatus.Failed, "COPY"), "9.1");
                copying = true;
                expected = finished ? RequestStatus.Completed : RequestStatus.Failed;
                warning = finished
                    ? $"Job {job} request R-A was no longer COPYING; its COMPLETED mark was not recorded."
                    : $"Job {job} request R-A was no longer COPYING; its FAILED mark after failed copies was not recorded.";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
        // Passes 5 and 7 make no MIM call, so the request is cancelled at the moment the engine's own connection (told apart by
        // its application name) is about to send the request update.
        var tag = "RequestGuardTest-" + Guid.NewGuid().ToString("N");
        var engineRepo = new Repository(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MimVna"] = new SqlConnectionStringBuilder(_db.ConnectionString) { ApplicationName = tag }.ConnectionString
        }).Build());
        using var hook = SqlCommandHook.OnBefore(tag, sql => refused && sql.Contains("UPDATE mvr.Request SET Status"), () => CancelRequestNow(request));
        var engine = Engine(repo: engineRepo);

        if (copying) await engine.CloseRequestsAsync(CancellationToken.None);
        else await engine.RunSelectionAsync(CancellationToken.None);

        var (status, message) = await RequestAsync(request);
        var decisions = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.RequestSeries WHERE RequestPk = @request", new { request });
        var pendingCopies = await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.Transfer WHERE JobId = @job AND Kind = 'COPY' AND Status = 'PENDING'", new { job });
        var seeded = copying ? 1 : 0;
        if (refused)
            Assert.Multiple(
                () => Assert.True(hook.Fired, "the diagnostic hook never fired; the request was not cancelled before its update"),
                () => Assert.Equal((RequestStatus.Cancelled, "Job cancelled."), (status, message)),
                () => Assert.Equal(new[] { warning }, Warnings),
                () => Assert.Equal(seeded, decisions),   // a refused selection stores no decisions
                () => Assert.Equal(0, pendingCopies),    // and queues no copy
                () => Assert.Empty(_log.At(LogLevel.Error)));
        else
            Assert.Multiple(
                () => Assert.Equal(expected, status),
                () => Assert.Empty(Warnings),
                () => Assert.Equal(seeded + (selection ? 1 : 0), decisions),
                () => Assert.Equal(selection ? 1 : 0, pendingCopies),
                () => Assert.Empty(_log.At(LogLevel.Error)));
    }

    // Issue #11: many warned copies of one request fold into one summary -------------------------

    /// <summary>
    /// Attaches <paramref name="count"/> more SUBMITTED COPY transfers to an existing request. Each is meant to move two series
    /// (all MR) and its fake job history lists only the first, so each finishes with one unlisted series and one warning.
    /// </summary>
    private async Task AttachUnlistedCopiesAsync(long jobId, long request, int count)
    {
        for (var n = 1; n <= count; n++)
        {
            var i = n; // the history lambda runs later, so it must not capture the loop variable
            var mimJobId = "J-X" + i;
            var t = await SubmittedTransferAsync(jobId, mimJobId);
            await _db.ExecAsync("UPDATE mvr.Transfer SET Kind = 'COPY', RequestPk = @request, ExpectedSeriesCount = 2 WHERE TransferId = @t",
                new { request, t });
            await SeriesForCopyAsync(request, t, $"8.{i}.1", $"8.{i}.2");
            _mim.Get["job-history/" + mimJobId] = () => (HttpStatusCode.OK, CopyHistory(mimJobId, $"8.{i}.1"));
        }
    }

    private static readonly System.Text.RegularExpressions.Regex SummaryK = new(@"(\d+) (?:copy lists|copies list) fewer series than requested");

    [Fact]
    public async Task Warnings_past_1000_characters_fold_into_one_summary_of_the_warned_copies()
    {
        var job = await _db.SeedJobAsync();
        var (request, _) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        await _db.ExecAsync("UPDATE mvr.Request SET Message = N'Selected 1 study.' WHERE RequestPk = @request", new { request });
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        await AttachUnlistedCopiesAsync(job, request, 11); // 12 warned copies, about 100 characters of warning each
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);
        await engine.CloseRequestsAsync(CancellationToken.None);

        var (status, message) = await RequestAsync(request);
        Assert.Equal(RequestStatus.Completed, status);
        Assert.True(message!.Length <= 1000, $"message is {message.Length} characters");
        Assert.StartsWith("Selected 1 study.", message);
        var warned = await _db.ScalarAsync<int>(@"SELECT COUNT(*) FROM mvr.Transfer WHERE Kind = 'COPY' AND Status = 'FINISHED'
            AND FailureReason IS NOT NULL AND TransferId IN (SELECT CopyTransferId FROM mvr.RequestSeries WHERE RequestPk = @request)", new { request });
        Assert.Equal(12, warned);
        var summary = Assert.Single(SummaryK.Matches(message));
        Assert.Equal(warned, int.Parse(summary.Groups[1].Value));
        Assert.DoesNotContain("MIM job history lists", message);
        // Each warned copy left one MR series unlisted, so the totals are 12 MR.
        Assert.EndsWith(" 12 copies list fewer series than requested (unlisted: 12 MR); see COPY_SERIES_UNLISTED in the audit trail.", message);
    }

    [Fact]
    public async Task A_failed_request_with_many_warned_copies_leads_with_the_failure_and_ends_with_one_summary()
    {
        var job = await _db.SeedJobAsync();
        var (request, _) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        var failed = await _db.SeedTransferAsync(job, TransferStatus.Failed, "COPY");
        await _db.ExecAsync("UPDATE mvr.Transfer SET FailureReason = N'HTTP_400' WHERE TransferId = @failed", new { failed });
        await SeriesForCopyAsync(request, failed, "9.3");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        await AttachUnlistedCopiesAsync(job, request, 11); // 12 warned copies and 1 failed copy
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);
        await engine.CloseRequestsAsync(CancellationToken.None);

        var (status, message) = await RequestAsync(request);
        Assert.Equal(RequestStatus.Failed, status);
        Assert.True(message!.Length <= 1000, $"message is {message.Length} characters");
        Assert.StartsWith("1 of 13 copy transfers failed: HTTP_400", message);
        Assert.EndsWith(" 12 copies list fewer series than requested (unlisted: 12 MR); see COPY_SERIES_UNLISTED in the audit trail.", message);
        var summary = Assert.Single(SummaryK.Matches(message));
        Assert.Equal(12, int.Parse(summary.Groups[1].Value));
        Assert.DoesNotContain("MIM job history lists", message);
    }

    // Issue #10: a job with a warned copy closes COMPLETED_WITH_ISSUES ---------------------------

    /// <summary>Seeds a request in the given (terminal) status for a job; returns its key.</summary>
    private async Task<long> RequestWithStatusAsync(long jobId, string requestId, string status) =>
        await _db.ScalarAsync<long>(@"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
            OUTPUT INSERTED.RequestPk VALUES (@jobId, @requestId, 2, 'SYNTH0001', '2016-02-01', '2016-01-01', '2016-03-01', @status)",
            new { jobId, requestId, status });

    /// <summary>Seeds a FINISHED transfer of the given kind with a FailureReason (the copy-warning shape) and links it to a request.</summary>
    private async Task<long> FinishedTransferWithReasonAsync(long jobId, long request, string kind, string? reason)
    {
        var t = await _db.SeedTransferAsync(jobId, TransferStatus.Finished, kind);
        await _db.ExecAsync("UPDATE mvr.Transfer SET RequestPk = @request, FailureReason = @reason WHERE TransferId = @t", new { request, reason, t });
        return t;
    }

    private async Task<(string Status, string Detail)> ClosedJobAsync(long job)
    {
        await Engine().CloseJobsAsync(CancellationToken.None);
        var status = (await _db.GetJobAsync(job)).Status;
        var detail = await _db.ScalarAsync<string>(
            "SELECT TOP (1) Detail FROM mvr.AuditEvent WHERE JobId = @job AND EventType LIKE 'JOB[_]%' ORDER BY AuditEventId DESC", new { job });
        return (status, detail);
    }

    [Fact]
    public async Task A_completed_job_with_a_warned_copy_closes_with_issues_and_counts_it()
    {
        var job = await _db.SeedJobAsync();
        var request = await RequestWithStatusAsync(job, "R-1", RequestStatus.Completed);
        await FinishedTransferWithReasonAsync(job, request, "COPY", "MIM job history lists 1 of 2 series; 1 MR not listed.");

        var (status, detail) = await ClosedJobAsync(job);

        Assert.Equal(JobStatus.CompletedWithIssues, status);
        Assert.Equal("COMPLETED=1, UNLISTED_COPIES=1", detail);
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE JobId = @job AND EventType = 'JOB_COMPLETED_WITH_ISSUES'", new { job }));
    }

    [Fact]
    public async Task One_warned_copy_shared_by_two_requests_counts_once()
    {
        var job = await _db.SeedJobAsync();
        var a = await RequestWithStatusAsync(job, "R-A", RequestStatus.Completed);
        var b = await RequestWithStatusAsync(job, "R-B", RequestStatus.Completed);
        var t = await FinishedTransferWithReasonAsync(job, a, "COPY", "MIM job history lists 1 of 3 series; 2 MR not listed.");
        await SeriesForCopyAsync(a, t, "9.1");
        await SeriesForCopyAsync(b, t, "9.2");

        var (status, detail) = await ClosedJobAsync(job);

        Assert.Equal(JobStatus.CompletedWithIssues, status);
        Assert.Equal("COMPLETED=2, UNLISTED_COPIES=1", detail);
    }

    [Fact]
    public async Task A_warned_copy_and_a_failed_request_report_both()
    {
        var job = await _db.SeedJobAsync();
        var ok = await RequestWithStatusAsync(job, "R-OK", RequestStatus.Completed);
        await RequestWithStatusAsync(job, "R-BAD", RequestStatus.Failed);
        await FinishedTransferWithReasonAsync(job, ok, "COPY", "MIM job history lists 1 of 2 series; 1 MR not listed.");

        var (status, detail) = await ClosedJobAsync(job);

        Assert.Equal(JobStatus.CompletedWithIssues, status);
        Assert.Contains("FAILED=1", detail);
        Assert.EndsWith(", UNLISTED_COPIES=1", detail);
    }

    [Fact]
    public async Task A_finished_retrieve_with_a_reason_does_not_make_the_job_complete_with_issues()
    {
        var job = await _db.SeedJobAsync();
        var request = await RequestWithStatusAsync(job, "R-1", RequestStatus.Completed);
        await FinishedTransferWithReasonAsync(job, request, "RETRIEVE", "A reason on a RETRIEVE is not a copy warning.");

        var (status, detail) = await ClosedJobAsync(job);

        Assert.Equal(JobStatus.Completed, status);
        Assert.Equal("COMPLETED=1", detail);
    }

    [Fact]
    public async Task A_job_without_warned_copies_closes_completed_with_the_detail_unchanged()
    {
        var job = await _db.SeedJobAsync();
        var request = await RequestWithStatusAsync(job, "R-1", RequestStatus.Completed);
        await FinishedTransferWithReasonAsync(job, request, "COPY", null);

        var (status, detail) = await ClosedJobAsync(job);

        Assert.Equal(JobStatus.Completed, status);
        Assert.Equal("COMPLETED=1", detail);
        Assert.DoesNotContain("UNLISTED_COPIES", detail);
    }

    /// <summary>Issue #16: a warning written by the poll (not seeded by hand) makes the job close with issues.</summary>
    [Fact]
    public async Task A_copy_the_poll_finishes_with_a_warning_closes_the_job_with_issues()
    {
        var job = await _db.SeedJobAsync();
        await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        var engine = Engine();

        await engine.PollSubmittedAsync(CancellationToken.None);
        await engine.CloseRequestsAsync(CancellationToken.None);
        var (status, detail) = await ClosedJobAsync(job);

        Assert.Equal(JobStatus.CompletedWithIssues, status);
        Assert.Equal("COMPLETED=1, UNLISTED_COPIES=1", detail);
    }

    // Issue #19: cancelling a job keeps the copy warnings already in a request's message ----------

    [Fact]
    public async Task Cancelling_a_job_puts_job_cancelled_first_and_keeps_the_message_and_its_warnings()
    {
        var job = await _db.SeedJobAsync();
        var (copying, _) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        var warning = RequestMessage.UnlistedWarning(1, 2, ["MR"]);
        await _db.ExecAsync("UPDATE mvr.Request SET Message = @m WHERE RequestPk = @copying",
            new { m = "2 of 2 studies selected (3 series). " + warning, copying });
        var pending = await RequestWithStatusAsync(job, "R-P", RequestStatus.Pending);
        var done = await RequestWithStatusAsync(job, "R-D", RequestStatus.Completed);
        await _db.ExecAsync("UPDATE mvr.Request SET Message = N'1 of 1 studies selected (1 series).' WHERE RequestPk = @done", new { done });

        await _db.CreateRepository().CancelJobWorkAsync(job, CancellationToken.None);

        Assert.Equal((RequestStatus.Cancelled, "Job cancelled. 2 of 2 studies selected (3 series). " + warning), await RequestAsync(copying));
        Assert.Equal((RequestStatus.Cancelled, "Job cancelled."), await RequestAsync(pending));
        Assert.Equal((RequestStatus.Completed, "1 of 1 studies selected (1 series)."), await RequestAsync(done));
    }

    [Fact]
    public async Task Cancelling_a_job_keeps_a_summary_and_a_copy_finishing_later_still_adds_its_warning()
    {
        var job = await _db.SeedJobAsync();
        var (request, _) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        var summary = "3 copies list fewer series than requested (unlisted: 3 MR); see COPY_SERIES_UNLISTED in the audit trail.";
        await _db.ExecAsync("UPDATE mvr.Request SET Message = @summary WHERE RequestPk = @request", new { summary, request });

        await _db.CreateRepository().CancelJobWorkAsync(job, CancellationToken.None);
        Assert.Equal((RequestStatus.Cancelled, "Job cancelled. " + summary), await RequestAsync(request));

        // The SUBMITTED copy is still tracked; when it finishes with a warning, the summary is updated.
        _mim.Get["job-history/J-C"] = () => (HttpStatusCode.OK, CopyHistory("J-C", "9.1"));
        await Engine().PollSubmittedAsync(CancellationToken.None);

        Assert.Equal((RequestStatus.Cancelled,
            "Job cancelled. 4 copies list fewer series than requested (unlisted: 4 MR); see COPY_SERIES_UNLISTED in the audit trail."),
            await RequestAsync(request));
    }

    [Fact]
    public async Task Cancelling_a_job_whose_request_message_is_full_folds_the_warnings_and_stays_within_1000()
    {
        var job = await _db.SeedJobAsync();
        var (request, _) = await SubmittedCopyAsync(job, "J-C", "9.1", "9.2");
        var warnings = string.Join(" ", Enumerable.Repeat(RequestMessage.UnlistedWarning(1, 2, ["MR"]), 8));
        var note = "Note" + new string('x', 1000 - 1 - warnings.Length - 5) + ".";
        var full = note + " " + warnings;
        Assert.Equal(1000, full.Length);
        await _db.ExecAsync("UPDATE mvr.Request SET Message = @full WHERE RequestPk = @request", new { full, request });

        await _db.CreateRepository().CancelJobWorkAsync(job, CancellationToken.None);

        var (status, message) = await RequestAsync(request);
        Assert.Equal(RequestStatus.Cancelled, status);
        Assert.True(message!.Length <= 1000, $"message is {message.Length} characters");
        Assert.StartsWith("Job cancelled. Notexxx", message);
        Assert.EndsWith(" 8 copies list fewer series than requested (unlisted: 8 MR); see COPY_SERIES_UNLISTED in the audit trail.", message);
        Assert.Equal(JobStatus.Cancelled, (await _db.GetJobAsync(job)).Status);
    }

    // M-c / L-c ------------------------------------------------------------------------------

    [Fact]
    public async Task Reconciliation_adopts_every_job_of_a_split_submission()
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15);
        _mim.RecentActivity["FINISHED"] = new[] { History("J-A", "FINISHED", true), History("J-B", "FINISHED", true) };

        await Engine().ReconcileUnknownAsync(CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, rec.Status);
        var adopted = new[] { rec.MimJobId! }.Concat((rec.AdditionalMimJobIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)).Order();
        Assert.Equal(new[] { "J-A", "J-B" }, adopted);
        Assert.Equal($"Adopted MIM job(s) {rec.MimJobId}, {rec.AdditionalMimJobIds} after an uncertain submission.", await AuditDetailsAsync(t, "RECONCILED"));
    }

    [Fact]
    public async Task A_failed_mim_job_with_no_series_does_not_block_resubmission()
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, minutesAgo: 15, attempts: 1);
        _mim.RecentActivity["FAILED"] = new[] { History("J-F", "FAILED", withSeries: false) };

        await Engine().ReconcileUnknownAsync(CancellationToken.None);

        Assert.Equal(TransferStatus.Pending, (await _db.GetTransferAsync(t)).Status);
    }

    // L-d ------------------------------------------------------------------------------------

    [Fact]
    public async Task An_auth_failure_pauses_both_submission_passes()
    {
        var job = await _db.SeedJobAsync();
        await _db.SeedTransferAsync(job, TransferStatus.Pending, "RETRIEVE");
        await _db.SeedTransferAsync(job, TransferStatus.Pending, "COPY");
        _mim.Post = () => (HttpStatusCode.Unauthorized, "");
        var engine = Engine();

        await engine.SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);
        await engine.SubmitPendingAsync("COPY", 5, CancellationToken.None);
        await engine.SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None); // next tick, still paused

        Assert.Equal(1, _mim.PostCount);
    }

    // R1 gap: the single-instance lock is re-checked before every POST, not once per tick ----------

    [Fact]
    public async Task Losing_the_engine_lock_mid_pass_stops_further_submissions()
    {
        var job = await _db.SeedJobAsync();
        await _db.SeedTransferAsync(job, TransferStatus.Pending, "RETRIEVE");
        await _db.SeedTransferAsync(job, TransferStatus.Pending, "RETRIEVE");
        Microsoft.Data.SqlClient.SqlConnection? thief = null;
        _mim.Post = () =>
        {
            // While the first POST is in flight, this instance's lock session dies and another instance takes the lock.
            using (var admin = new Microsoft.Data.SqlClient.SqlConnection(_db.ConnectionString))
            {
                admin.Open();
                using var find = new Microsoft.Data.SqlClient.SqlCommand(
                    "SELECT request_session_id FROM sys.dm_tran_locks WHERE resource_type = 'APPLICATION' AND resource_database_id = DB_ID()", admin);
                if (find.ExecuteScalar() is int spid)
                {
                    using var kill = new Microsoft.Data.SqlClient.SqlCommand($"KILL {spid}", admin);
                    kill.ExecuteNonQuery();
                }
            }
            thief = new Microsoft.Data.SqlClient.SqlConnection(
                new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_db.ConnectionString) { Pooling = false }.ConnectionString);
            thief.Open();
            using var take = new Microsoft.Data.SqlClient.SqlCommand(
                "DECLARE @rc INT; EXEC @rc = sp_getapplock @Resource = 'MimVnaRetrieval.Engine', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT @rc;", thief);
            Assert.True(Convert.ToInt32(take.ExecuteScalar()) >= 0);
            return (HttpStatusCode.OK, "{\"acknowledged\":true,\"jobIds\":[\"J-" + Guid.NewGuid().ToString("N") + "\"]}");
        };

        try
        {
            await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);
        }
        finally
        {
            thief?.Dispose();
        }

        Assert.Equal(1, _mim.PostCount);
    }

    // M-d / M-i ------------------------------------------------------------------------------

    [Fact]
    public async Task A_job_id_already_attached_to_another_transfer_fails_this_one_for_review()
    {
        var job = await _db.SeedJobAsync();
        await SubmittedTransferAsync(job, "J-DUP");
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () => (HttpStatusCode.OK, "{\"acknowledged\":true,\"jobIds\":[\"J-DUP\"]}");

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Contains("J-DUP", rec.FailureReason);
        Assert.Equal(rec.FailureReason, await AuditDetailsAsync(t, "MIM_JOB_ID_CONFLICT"));
    }

    [Fact]
    public async Task An_overlong_job_id_is_treated_as_uncertain_instead_of_crashing_the_save()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        _mim.Post = () => (HttpStatusCode.OK, "{\"acknowledged\":true,\"jobIds\":[\"" + new string('j', 65) + "\"]}");

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        Assert.Equal(TransferStatus.Unknown, (await _db.GetTransferAsync(t)).Status);
    }

    [Fact]
    public async Task Many_job_ids_from_one_submission_are_all_stored()
    {
        var job = await _db.SeedJobAsync();
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending);
        var ids = Enumerable.Range(0, 40).Select(i => Guid.NewGuid().ToString()).ToList(); // ~1.5 KB of additional IDs
        _mim.Post = () => (HttpStatusCode.OK, JsonSerializer.Serialize(new { acknowledged = true, jobIds = ids }));

        await Engine().SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);

        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, rec.Status);
        Assert.Equal(39, rec.AdditionalMimJobIds!.Split(',').Length);
    }
}
