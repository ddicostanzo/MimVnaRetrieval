using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval;

/// <summary>Values of mvr.Job.Status (VARCHAR(32), limited by CK_Job_Status in 002_hardening.sql). The stored text is the upper-case form of each name.</summary>
public static class JobStatus
{
    /// <summary>
    /// Job status text stored in mvr.Job.Status. VALIDATED: accepted by intake, nothing submitted yet. RUNNING: the first transfer
    /// was claimed (set by SetJobRunningAsync). COMPLETED: every request is terminal with no FAILED or REVIEW_REQUIRED request
    /// and no warned copy. COMPLETED_WITH_ISSUES: finished with at least one FAILED or REVIEW_REQUIRED request, or at least one
    /// warned copy (a FINISHED COPY transfer whose FailureReason holds an unlisted-series warning; CountWarnedCopiesForJobAsync).
    /// CANCELLED: cancelled by an operator.
    /// </summary>
    public const string Validated = "VALIDATED", Running = "RUNNING", Completed = "COMPLETED",
                        CompletedWithIssues = "COMPLETED_WITH_ISSUES", Cancelled = "CANCELLED";
}

/// <summary>Values of mvr.Request.Status (VARCHAR(32), limited by CK_Request_Status in 002_hardening.sql).</summary>
public static class RequestStatus
{
    /// <summary>
    /// Request status text stored in mvr.Request.Status. PENDING: waiting for retrieval and selection. COPYING: series chosen and
    /// copy transfers queued. COMPLETED: all copies finished. NO_MATCH: no series matched. REVIEW_REQUIRED: selection could not
    /// decide automatically. FAILED: retrieval or copy failed. CANCELLED: the job was cancelled first.
    /// COMPLETED, NO_MATCH, REVIEW_REQUIRED, FAILED and CANCELLED are terminal.
    /// </summary>
    public const string Pending = "PENDING", Copying = "COPYING", Completed = "COMPLETED", NoMatch = "NO_MATCH",
                        Review = "REVIEW_REQUIRED", Failed = "FAILED", Cancelled = "CANCELLED";
}

/// <summary>Values of mvr.Transfer.Status (VARCHAR(16), limited by CK_Transfer_Status in 002_hardening.sql), plus the terminal set.</summary>
public static class TransferStatus
{
    /// <summary>
    /// Transfer status text stored in mvr.Transfer.Status. PENDING: waiting to be submitted (possibly until NextAttemptAt).
    /// UNKNOWN: claimed and being sent, or sent with an uncertain outcome; needs reconciliation. SUBMITTED: MIM returned a job ID.
    /// FINISHED: the MIM job finished. NO_SERIES: MIM found nothing to transfer. FAILED: gave up. CANCELLED: cancelled before submission.
    /// </summary>
    public const string Pending = "PENDING", Unknown = "UNKNOWN", Submitted = "SUBMITTED", Finished = "FINISHED",
                        NoSeries = "NO_SERIES", Failed = "FAILED", Cancelled = "CANCELLED";
    /// <summary>Statuses a transfer never leaves: FINISHED, NO_SERIES, FAILED and CANCELLED.</summary>
    public static readonly string[] Terminal = { Finished, NoSeries, Failed, Cancelled };
}

// ---- Row types (Dapper) ----------------------------------------------------------------------

/// <summary>A row of mvr.Job as read by Dapper (SELECT *). Property names equal column names; columns without a property here (Description, Protocol, SourceFileSha256, StagingName, StagingLocationJson) are ignored.</summary>
public sealed class JobRecord
{
    /// <summary>mvr.Job.JobId: identity key.</summary>
    public long JobId { get; set; }
    /// <summary>mvr.Job.JobName: the --job-name from the file (NVARCHAR(64)).</summary>
    public string JobName { get; set; } = "";
    /// <summary>mvr.Job.Owner: the --owner text from the file (NVARCHAR(128)); supplied by the submitter, not an authenticated identity.</summary>
    public string Owner { get; set; } = "";
    /// <summary>mvr.Job.ProcessingFilePath: path of the job file in the Processing folder; replaced by the archive path once results are written.</summary>
    public string ProcessingFilePath { get; set; } = "";
    /// <summary>mvr.Job.SourceFileName: the original file name.</summary>
    public string SourceFileName { get; set; } = "";
    /// <summary>mvr.Job.SourceName: the --source reference as written in the file (AE title or GUID).</summary>
    public string SourceName { get; set; } = "";
    /// <summary>mvr.Job.SourceLocationJson: the resolved source <see cref="DataLocation"/> as JSON.</summary>
    public string SourceLocationJson { get; set; } = "";
    /// <summary>mvr.Job.StagingListJson: the resolved staging patient list <see cref="DataLocation"/> as JSON; the search location of copy transfers.</summary>
    public string StagingListJson { get; set; } = "";
    /// <summary>mvr.Job.DestinationName: the --destination reference as written in the file.</summary>
    public string DestinationName { get; set; } = "";
    /// <summary>mvr.Job.DestinationJson: the resolved destination <see cref="DataLocation"/> as JSON, stored without its uniqueId (see ResolvedLocations.CopyDestination).</summary>
    public string DestinationJson { get; set; } = "";
    /// <summary>mvr.Job.FinalOperation: COPY or MOVE (CK_Job_FinalOp); the type of copy transfers. Defaults to COPY.</summary>
    public string FinalOperation { get; set; } = "COPY";
    /// <summary>mvr.Job.WindowDays: days either side of each reference date that studies are searched.</summary>
    public int WindowDays { get; set; }
    /// <summary>mvr.Job.Modalities: the requested modality codes, comma separated (NVARCHAR(128)).</summary>
    public string Modalities { get; set; } = "";
    /// <summary>mvr.Job.ExcludeSeries: series-description terms to exclude, semicolon separated; null when none.</summary>
    public string? ExcludeSeries { get; set; }
    /// <summary>mvr.Job.SelectionRule: the --selection rule name (VARCHAR(32)).</summary>
    public string SelectionRule { get; set; } = "";
    /// <summary>mvr.Job.MaxConcurrent: per-job cap on active RETRIEVE transfers; null means only the global cap applies.</summary>
    public int? MaxConcurrent { get; set; }
    /// <summary>mvr.Job.RequestCount: number of request rows created for the job.</summary>
    public int RequestCount { get; set; }
    /// <summary>mvr.Job.Status: one of <see cref="JobStatus"/>.</summary>
    public string Status { get; set; } = "";
    /// <summary>mvr.Job.CancelRequested: true once an operator asked for cancellation; stops new submissions.</summary>
    public bool CancelRequested { get; set; }
    /// <summary>mvr.Job.ResultsWritten: true once the result files have been written for the finished job.</summary>
    public bool ResultsWritten { get; set; }
    /// <summary>mvr.Job.CreatedAt: when intake stored the job (database default).</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>mvr.Job.StartedAt: when the job first became RUNNING; null before that.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>mvr.Job.CompletedAt: when the job reached a final status; null while active.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>A row of mvr.Request as read by Dapper (SELECT *): one line of the job file. The UpdatedAt column has no property and is ignored.</summary>
public sealed class RequestRecord
{
    /// <summary>mvr.Request.RequestPk: identity key.</summary>
    public long RequestPk { get; set; }
    /// <summary>mvr.Request.JobId: owning job.</summary>
    public long JobId { get; set; }
    /// <summary>mvr.Request.RequestId: the request_id from the file; unique within the job.</summary>
    public string RequestId { get; set; } = "";
    /// <summary>mvr.Request.LineNumber: line in the submitted file.</summary>
    public int LineNumber { get; set; }
    /// <summary>mvr.Request.Mrn: the patient's MRN (PHI), used as the PatientId filter.</summary>
    public string Mrn { get; set; } = "";
    /// <summary>mvr.Request.ReferenceDate: the date the window is centred on.</summary>
    public DateTime ReferenceDate { get; set; }
    /// <summary>mvr.Request.WindowStart: ReferenceDate minus the job's WindowDays (inclusive).</summary>
    public DateTime WindowStart { get; set; }
    /// <summary>mvr.Request.WindowEnd: ReferenceDate plus the job's WindowDays (inclusive).</summary>
    public DateTime WindowEnd { get; set; }
    /// <summary>mvr.Request.StudyDescriptionContains: optional text the study description must contain; null for no filter.</summary>
    public string? StudyDescriptionContains { get; set; }
    /// <summary>mvr.Request.Comment: free text from the file; null when blank.</summary>
    public string? Comment { get; set; }
    /// <summary>mvr.Request.Status: one of <see cref="RequestStatus"/>.</summary>
    public string Status { get; set; } = "";
    /// <summary>mvr.Request.MatchedStudyCount: studies inside the window; null until selection has run.</summary>
    public int? MatchedStudyCount { get; set; }
    /// <summary>mvr.Request.SelectedSeriesCount: series chosen for copying; null until selection has run.</summary>
    public int? SelectedSeriesCount { get; set; }
    /// <summary>mvr.Request.Message: explanation shown in the results (review reason, failure text); null when none.</summary>
    public string? Message { get; set; }
}

/// <summary>A row of mvr.Transfer as read by Dapper (SELECT *): one POST /transfer to MIM. Columns without a property (LastCheckedAt, CompletedAt, SeriesCount, CreatedAt) are ignored.</summary>
public sealed class TransferRecord
{
    /// <summary>mvr.Transfer.TransferId: identity key.</summary>
    public long TransferId { get; set; }
    /// <summary>mvr.Transfer.JobId: owning job.</summary>
    public long JobId { get; set; }
    /// <summary>mvr.Transfer.Kind: RETRIEVE (VNA to MIM receiver) or COPY (staging list to destination list).</summary>
    public string Kind { get; set; } = "";
    /// <summary>mvr.Transfer.RequestPk: the request a COPY serves; null for RETRIEVE (linked through mvr.RequestRetrieval).</summary>
    public long? RequestPk { get; set; }
    /// <summary>mvr.Transfer.Mrn: the patient's MRN (PHI) the transfer concerns.</summary>
    public string? Mrn { get; set; }
    /// <summary>mvr.Transfer.Modality: modality code of a RETRIEVE; null for COPY.</summary>
    public string? Modality { get; set; }
    /// <summary>mvr.Transfer.WindowStart: first study date of a RETRIEVE (merged window); null for COPY.</summary>
    public DateTime? WindowStart { get; set; }
    /// <summary>mvr.Transfer.WindowEnd: last study date of a RETRIEVE; null for COPY.</summary>
    public DateTime? WindowEnd { get; set; }
    /// <summary>mvr.Transfer.Status: one of <see cref="TransferStatus"/>.</summary>
    public string Status { get; set; } = "";
    /// <summary>mvr.Transfer.PayloadJson: the exact POST /transfer body, resent unchanged on every attempt.</summary>
    public string PayloadJson { get; set; } = "";
    /// <summary>mvr.Transfer.ExpectedSeriesCount: number of series a COPY should move; null for RETRIEVE.</summary>
    public int? ExpectedSeriesCount { get; set; }
    /// <summary>mvr.Transfer.Attempts: submissions begun; incremented by BeginSubmitAsync and decremented when a submission is reverted.</summary>
    public int Attempts { get; set; }
    /// <summary>Identifies the current submission claim (set by BeginSubmit); later transitions must present it.</summary>
    public Guid? ClaimToken { get; set; }
    /// <summary>Endpoint and timeout fingerprint captured only for a COPY claimed in exclusive mode.</summary>
    public string? RecoveryKey { get; set; }
    /// <summary>Fixed SQL-clock deadline for the uncertain submission. Null on legacy rows.</summary>
    public DateTimeOffset? ReconcileAt { get; set; }
    /// <summary>True while a failed transfer may still have remote effects. Blocks overlapping claims until reviewed.</summary>
    public bool NeedsReview { get; set; }
    /// <summary>mvr.Transfer.NextAttemptAt: earliest time a PENDING transfer may be submitted; null means now.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }
    /// <summary>mvr.Transfer.SubmittedAt: when the latest submission began (set before the HTTP call).</summary>
    public DateTimeOffset? SubmittedAt { get; set; }
    /// <summary>mvr.Transfer.MimJobId: first MIM job ID returned (VARCHAR(64), unique when set); null until SUBMITTED.</summary>
    public string? MimJobId { get; set; }
    /// <summary>mvr.Transfer.AdditionalMimJobIds: further job IDs from the same submission, comma separated; null when there is only one.</summary>
    public string? AdditionalMimJobIds { get; set; }
    /// <summary>mvr.Transfer.MimStatus: last MIM job status seen while polling (text, may join several statuses).</summary>
    public string? MimStatus { get; set; }
    /// <summary>mvr.Transfer.FailureReason: last error or retry reason; null when none.</summary>
    public string? FailureReason { get; set; }
}

/// <summary>A row of mvr.RetrievedSeries: a series MIM reported for a finished RETRIEVE transfer. Also the input of selection.</summary>
public sealed class SeriesRecord
{
    /// <summary>mvr.RetrievedSeries.TransferId: the RETRIEVE transfer that brought the series in. Set by FinishRetrievalAsync.</summary>
    public long TransferId { get; set; }
    /// <summary>mvr.RetrievedSeries.SeriesInstanceUid: DICOM series UID; with TransferId the primary key.</summary>
    public string SeriesInstanceUid { get; set; } = "";
    /// <summary>mvr.RetrievedSeries.StudyInstanceUid: DICOM study UID; null if MIM omitted it.</summary>
    public string? StudyInstanceUid { get; set; }
    /// <summary>mvr.RetrievedSeries.StudyDate: calendar date of the study; null if unknown.</summary>
    public DateTime? StudyDate { get; set; }
    /// <summary>mvr.RetrievedSeries.StudyDateTime: study timestamp text as MIM wrote it (VARCHAR(40)); null if unknown.</summary>
    public string? StudyDateTime { get; set; }
    /// <summary>mvr.RetrievedSeries.Modality: DICOM modality code.</summary>
    public string? Modality { get; set; }
    /// <summary>mvr.RetrievedSeries.StudyDescription: DICOM study description.</summary>
    public string? StudyDescription { get; set; }
    /// <summary>mvr.RetrievedSeries.SeriesDescription: DICOM series description.</summary>
    public string? SeriesDescription { get; set; }
    /// <summary>mvr.RetrievedSeries.PatientId: the patient ID MIM reported (the MRN; PHI).</summary>
    public string? PatientId { get; set; }
}

/// <summary>A mvr.RequestSeries row reduced to what a COPY transfer's completion check needs.</summary>
public sealed class CopySeriesRow
{
    /// <summary>mvr.RequestSeries.RequestPk: the request that selected the series.</summary>
    public long RequestPk { get; set; }
    /// <summary>mvr.RequestSeries.SeriesInstanceUid.</summary>
    public string SeriesInstanceUid { get; set; } = "";
    /// <summary>mvr.RequestSeries.Modality; null when unknown.</summary>
    public string? Modality { get; set; }
}

/// <summary>A transfer's Status and FailureReason columns, for queries that only need the state of related transfers.</summary>
public sealed class StatusReason
{
    /// <summary>mvr.Transfer.Status text.</summary>
    public string Status { get; set; } = "";
    /// <summary>mvr.Transfer.FailureReason; null when none.</summary>
    public string? FailureReason { get; set; }
}

/// <summary>A series UID with the COPY transfer queued for it (columns of mvr.RequestSeries).</summary>
public sealed class UidTransfer
{
    /// <summary>mvr.RequestSeries.SeriesInstanceUid.</summary>
    public string SeriesInstanceUid { get; set; } = "";
    /// <summary>mvr.RequestSeries.CopyTransferId: the COPY transfer that moves the series.</summary>
    public long CopyTransferId { get; set; }
}

/// <summary>Values for the INSERT INTO mvr.Job done by <see cref="Repository.CreateJobAsync"/>. Status is always VALIDATED and the other columns take their defaults. Properties map to the same-named columns.</summary>
public sealed class NewJob
{
    /// <summary>mvr.Job.JobName.</summary>
    public string JobName { get; set; } = "";
    /// <summary>mvr.Job.Owner.</summary>
    public string Owner { get; set; } = "";
    /// <summary>mvr.Job.Description (NVARCHAR(512)); null when absent.</summary>
    public string? Description { get; set; }
    /// <summary>mvr.Job.Protocol (NVARCHAR(64)), such as an IRB or project number; null when absent.</summary>
    public string? Protocol { get; set; }
    /// <summary>mvr.Job.SourceFileName.</summary>
    public string SourceFileName { get; set; } = "";
    /// <summary>mvr.Job.ProcessingFilePath.</summary>
    public string ProcessingFilePath { get; set; } = "";
    /// <summary>mvr.Job.SourceFileSha256: hex SHA-256 of the submitted file (CHAR(64)); unique, so a duplicate file cannot create a second job.</summary>
    public string SourceFileSha256 { get; set; } = "";
    /// <summary>mvr.Job.SourceName: the --source reference as written in the file.</summary>
    public string SourceName { get; set; } = "";
    /// <summary>mvr.Job.SourceLocationJson.</summary>
    public string SourceLocationJson { get; set; } = "";
    /// <summary>mvr.Job.StagingName: the --staging-ae reference as written in the file.</summary>
    public string StagingName { get; set; } = "";
    /// <summary>mvr.Job.StagingLocationJson: the resolved staging receiver as JSON.</summary>
    public string StagingLocationJson { get; set; } = "";
    /// <summary>mvr.Job.StagingListName: the --staging-list reference as written in the file.</summary>
    public string StagingListName { get; set; } = "";
    /// <summary>mvr.Job.StagingListJson.</summary>
    public string StagingListJson { get; set; } = "";
    /// <summary>mvr.Job.DestinationName: the --destination reference as written in the file.</summary>
    public string DestinationName { get; set; } = "";
    /// <summary>mvr.Job.DestinationJson.</summary>
    public string DestinationJson { get; set; } = "";
    /// <summary>mvr.Job.FinalOperation: COPY or MOVE. Defaults to COPY.</summary>
    public string FinalOperation { get; set; } = "COPY";
    /// <summary>mvr.Job.WindowDays.</summary>
    public int WindowDays { get; set; }
    /// <summary>mvr.Job.Modalities: comma separated.</summary>
    public string Modalities { get; set; } = "";
    /// <summary>mvr.Job.ExcludeSeries: semicolon separated; null when none.</summary>
    public string? ExcludeSeries { get; set; }
    /// <summary>mvr.Job.SelectionRule.</summary>
    public string SelectionRule { get; set; } = "";
    /// <summary>mvr.Job.MaxConcurrent; null for no per-job cap.</summary>
    public int? MaxConcurrent { get; set; }
    /// <summary>mvr.Job.RequestCount.</summary>
    public int RequestCount { get; set; }
}

/// <summary>
/// One RETRIEVE transfer to create for a job: a patient, a modality and a (merged) study-date window, which can serve several requests.
/// Stored as an mvr.Transfer row (Kind RETRIEVE) plus one mvr.RequestRetrieval row per request id.
/// </summary>
/// <param name="Mrn">The patient's MRN (PHI).</param>
/// <param name="Modality">DICOM modality code to retrieve.</param>
/// <param name="WindowStart">First study date, inclusive.</param>
/// <param name="WindowEnd">Last study date, inclusive.</param>
/// <param name="PayloadJson">The POST /transfer body to send, already serialized.</param>
/// <param name="RequestIds">The job's request ids (mvr.Request.RequestId) this retrieval serves.</param>
public sealed record NewRetrieval(string Mrn, string Modality, DateTime WindowStart, DateTime WindowEnd, string PayloadJson, IReadOnlyList<string> RequestIds);

/// <summary>
/// One COPY transfer to create for a request: a batch of selected series sent in a single POST /transfer. Stored as an
/// mvr.Transfer row (Kind COPY) that the request's mvr.RequestSeries rows point to.
/// </summary>
/// <param name="SeriesUids">SeriesInstanceUIDs in the batch; their count is the transfer's expected series count.</param>
/// <param name="PayloadJson">The POST /transfer body to send, already serialized.</param>
public sealed record NewCopy(IReadOnlyList<string> SeriesUids, string PayloadJson);

/// <summary>Per-request outcome read for the results file: selected columns of mvr.Request, one row per request.</summary>
public sealed class ResultRow
{
    /// <summary>mvr.Request.RequestId.</summary>
    public string RequestId { get; set; } = "";
    /// <summary>mvr.Request.LineNumber.</summary>
    public int LineNumber { get; set; }
    /// <summary>mvr.Request.ReferenceDate.</summary>
    public DateTime ReferenceDate { get; set; }
    /// <summary>mvr.Request.WindowStart.</summary>
    public DateTime WindowStart { get; set; }
    /// <summary>mvr.Request.WindowEnd.</summary>
    public DateTime WindowEnd { get; set; }
    /// <summary>mvr.Request.Status: one of <see cref="RequestStatus"/>.</summary>
    public string Status { get; set; } = "";
    /// <summary>mvr.Request.MatchedStudyCount; null if selection never ran.</summary>
    public int? MatchedStudyCount { get; set; }
    /// <summary>mvr.Request.SelectedSeriesCount; null if selection never ran.</summary>
    public int? SelectedSeriesCount { get; set; }
    /// <summary>mvr.Request.Message; null when none.</summary>
    public string? Message { get; set; }
}

/// <summary>One series considered for a request, read for the series manifest: mvr.RequestSeries joined to mvr.Request and, through CopyTransferId, to mvr.Transfer.</summary>
public sealed class ManifestRow
{
    /// <summary>mvr.Request.RequestId of the owning request.</summary>
    public string RequestId { get; set; } = "";
    /// <summary>mvr.RequestSeries.StudyDate.</summary>
    public DateTime? StudyDate { get; set; }
    /// <summary>mvr.RequestSeries.StudyInstanceUid.</summary>
    public string? StudyInstanceUid { get; set; }
    /// <summary>mvr.RequestSeries.SeriesInstanceUid.</summary>
    public string SeriesInstanceUid { get; set; } = "";
    /// <summary>mvr.RequestSeries.Modality.</summary>
    public string? Modality { get; set; }
    /// <summary>mvr.RequestSeries.StudyDescription.</summary>
    public string? StudyDescription { get; set; }
    /// <summary>mvr.RequestSeries.SeriesDescription.</summary>
    public string? SeriesDescription { get; set; }
    /// <summary>mvr.RequestSeries.Selected: true when selection chose the series for copying.</summary>
    public bool Selected { get; set; }
    /// <summary>mvr.RequestSeries.Reason: selection reason code for including or skipping the series.</summary>
    public string Reason { get; set; } = "";
    /// <summary>Status of the COPY transfer (mvr.Transfer.Status via CopyTransferId); null when the series was not selected.</summary>
    public string? CopyStatus { get; set; }
    /// <summary>MimJobId of that COPY transfer (mvr.Transfer.MimJobId); null until it is submitted.</summary>
    public string? CopyMimJobId { get; set; }
}

// ---- Repository ------------------------------------------------------------------------------

/// <summary>All SQL access to the mvr schema (Dapper over SqlClient), one short connection per call. Transfer submission transitions (BeginSubmit, MarkSubmitted, MarkTerminal, Requeue, RevertSubmit) are compare-and-swap on the current status and claim token, so a stale or racing engine cannot overwrite newer state; job and request updates documented as unconditional are not guarded.</summary>
public sealed class Repository
{
    private readonly string _cs;
    private static readonly string[] ActiveTransfer = { TransferStatus.Submitted, TransferStatus.Unknown };
    private static readonly string[] TerminalRequest =
        { RequestStatus.Completed, RequestStatus.NoMatch, RequestStatus.Review, RequestStatus.Failed, RequestStatus.Cancelled };

    /// <summary>Reads the connection string.</summary>
    /// <param name="config">Configuration holding ConnectionStrings:MimVna.</param>
    /// <exception cref="System.InvalidOperationException">The connection string is not configured.</exception>
    public Repository(IConfiguration config)
    {
        _cs = config.GetConnectionString("MimVna")
              ?? throw new InvalidOperationException("ConnectionStrings:MimVna is not configured.");
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var cn = new SqlConnection(_cs);
        await cn.OpenAsync(ct);
        return cn;
    }

    /// <summary>
    /// A VARCHAR parameter. Dapper sends .NET strings as NVARCHAR; comparing that with a VARCHAR/CHAR column converts the
    /// column side and can turn an index seek into a scan. Use for lookups on Status, Kind, SHA-256 and MIM job IDs.
    /// </summary>
    private static DbString Ansi(string? value, int length) => new() { Value = value, IsAnsi = true, Length = length };

    private static DbString[] Ansi(IEnumerable<string> values, int length) => values.Select(v => Ansi(v, length)).ToArray();

    private static CommandDefinition Cmd(string sql, object? p, CancellationToken ct, IDbTransaction? tx = null) =>
        new(sql, p, tx, cancellationToken: ct);

    // ---- Jobs ------------------------------------------------------------------------------

    /// <summary>Looks up a job by the SHA-256 of its file, to detect a file that was already submitted.</summary>
    /// <param name="sha256">Hex SHA-256 of the file (matched against mvr.Job.SourceFileSha256).</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The existing job id, or null when no job has that hash.</returns>
    public async Task<long?> FindJobByHashAsync(string sha256, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<long?>(Cmd("SELECT JobId FROM mvr.Job WHERE SourceFileSha256 = @sha256", new { sha256 = Ansi(sha256, 64) }, ct));
    }

    /// <summary>Checks whether a job already records this Processing path (mvr.Job.ProcessingFilePath).</summary>
    /// <param name="path">Full path of the file in the Processing folder.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when a job row exists for the path.</returns>
    public async Task<bool> IsProcessingFileRegisteredAsync(string path, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd("SELECT COUNT(1) FROM mvr.Job WHERE ProcessingFilePath = @path", new { path }, ct)) > 0;
    }

    /// <summary>
    /// Creates a job in one transaction: the mvr.Job row (Status VALIDATED), an mvr.Request row per file row (status PENDING,
    /// window = reference date +/- windowDays), an mvr.Transfer row per retrieval (RETRIEVE, PENDING), the mvr.RequestRetrieval
    /// links, and the audit events: JOB_ACCEPTED (the number of requests and retrievals, the destination and the owner) and
    /// one JOB_WARNING per warning. All or nothing: a failure rolls everything back, so no job exists without its audit events.
    /// </summary>
    /// <param name="job">Job column values.</param>
    /// <param name="rows">Parsed file rows, one request each.</param>
    /// <param name="windowDays">Days either side of each reference date; sets each request's WindowStart and WindowEnd.</param>
    /// <param name="retrievals">Retrieval transfers to create; each lists the request ids it serves, which must appear in <paramref name="rows"/>.</param>
    /// <param name="warnings">Parse warnings of the accepted file (<see cref="JobParseResult.Warnings"/>), audited in the order given; each is truncated to 2000 characters. Empty for none.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The new JobId.</returns>
    /// <exception cref="System.Collections.Generic.KeyNotFoundException">A retrieval names a request id that is not in <paramref name="rows"/>; the transaction is rolled back.</exception>
    public async Task<long> CreateJobAsync(NewJob job, IReadOnlyList<JobRow> rows, int windowDays,
                                           IReadOnlyList<NewRetrieval> retrievals, IReadOnlyList<string> warnings, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);

        var jobId = await cn.ExecuteScalarAsync<long>(Cmd(@"
INSERT INTO mvr.Job (JobName, Owner, Description, Protocol, SourceFileName, ProcessingFilePath, SourceFileSha256,
    SourceName, SourceLocationJson, StagingName, StagingLocationJson, StagingListName, StagingListJson,
    DestinationName, DestinationJson, FinalOperation, WindowDays, Modalities, ExcludeSeries, SelectionRule,
    MaxConcurrent, RequestCount, Status)
OUTPUT INSERTED.JobId
VALUES (@JobName, @Owner, @Description, @Protocol, @SourceFileName, @ProcessingFilePath, @SourceFileSha256,
    @SourceName, @SourceLocationJson, @StagingName, @StagingLocationJson, @StagingListName, @StagingListJson,
    @DestinationName, @DestinationJson, @FinalOperation, @WindowDays, @Modalities, @ExcludeSeries, @SelectionRule,
    @MaxConcurrent, @RequestCount, 'VALIDATED');", job, ct, tx));

        var pkByRequestId = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            var pk = await cn.ExecuteScalarAsync<long>(Cmd(@"
INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd,
    StudyDescriptionContains, Comment, Status)
OUTPUT INSERTED.RequestPk
VALUES (@JobId, @RequestId, @LineNumber, @Mrn, @ReferenceDate, @WindowStart, @WindowEnd,
    @StudyDescriptionContains, @Comment, 'PENDING');",
                new
                {
                    JobId = jobId, r.RequestId, r.LineNumber, r.Mrn, r.ReferenceDate,
                    WindowStart = r.ReferenceDate.AddDays(-windowDays),
                    WindowEnd = r.ReferenceDate.AddDays(windowDays),
                    r.StudyDescriptionContains, r.Comment
                }, ct, tx));
            pkByRequestId[r.RequestId] = pk;
        }

        foreach (var ret in retrievals)
        {
            var transferId = await cn.ExecuteScalarAsync<long>(Cmd(@"
INSERT INTO mvr.Transfer (JobId, Kind, Mrn, Modality, WindowStart, WindowEnd, Status, PayloadJson)
OUTPUT INSERTED.TransferId
VALUES (@JobId, 'RETRIEVE', @Mrn, @Modality, @WindowStart, @WindowEnd, 'PENDING', @PayloadJson);",
                new { JobId = jobId, ret.Mrn, ret.Modality, ret.WindowStart, ret.WindowEnd, ret.PayloadJson }, ct, tx));

            foreach (var rid in ret.RequestIds)
                await cn.ExecuteAsync(Cmd("INSERT INTO mvr.RequestRetrieval (RequestPk, TransferId) VALUES (@pk, @transferId);",
                    new { pk = pkByRequestId[rid], transferId }, ct, tx));
        }

        // The audit events share the job's transaction: a job never exists without them (issue #8).
        await cn.ExecuteAsync(Cmd("INSERT INTO mvr.AuditEvent (JobId, EventType, Detail) VALUES (@jobId, 'JOB_ACCEPTED', @detail)",
            new
            {
                jobId,
                detail = MimAssistantClient.Truncate(
                    $"{rows.Count} requests, {retrievals.Count} VNA retrievals, destination '{job.DestinationName}', owner '{job.Owner}'.", 2000)
            }, ct, tx));
        foreach (var w in warnings)
            await cn.ExecuteAsync(Cmd("INSERT INTO mvr.AuditEvent (JobId, EventType, Detail) VALUES (@jobId, 'JOB_WARNING', @detail)",
                new { jobId, detail = MimAssistantClient.Truncate(w, 2000) }, ct, tx));

        await tx.CommitAsync(ct);
        return jobId;
    }

    /// <summary>Reads one job.</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The job, or null when it does not exist.</returns>
    public async Task<JobRecord?> GetJobAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.QuerySingleOrDefaultAsync<JobRecord>(Cmd("SELECT * FROM mvr.Job WHERE JobId = @jobId", new { jobId }, ct));
    }

    /// <summary>Reads all jobs whose status is in a set.</summary>
    /// <param name="statuses">Values of <see cref="JobStatus"/>.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Matching jobs ordered by JobId.</returns>
    public async Task<List<JobRecord>> GetJobsByStatusAsync(IEnumerable<string> statuses, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<JobRecord>(Cmd("SELECT * FROM mvr.Job WHERE Status IN @statuses ORDER BY JobId", new { statuses = Ansi(statuses, 32) }, ct))).ToList();
    }

    /// <summary>Reads finished jobs (COMPLETED, COMPLETED_WITH_ISSUES or CANCELLED) whose result files have not been written yet (ResultsWritten = 0).</summary>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The jobs still owed result files.</returns>
    public async Task<List<JobRecord>> GetJobsNeedingResultsAsync(CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<JobRecord>(Cmd(@"
SELECT * FROM mvr.Job WHERE ResultsWritten = 0 AND Status IN ('COMPLETED','COMPLETED_WITH_ISSUES','CANCELLED')", null, ct))).ToList();
    }

    /// <summary>Marks a VALIDATED job RUNNING and sets StartedAt if empty. Does nothing for a job in any other status.</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    public async Task SetJobRunningAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Job SET Status = 'RUNNING', StartedAt = COALESCE(StartedAt, SYSDATETIMEOFFSET())
WHERE JobId = @jobId AND Status = 'VALIDATED'", new { jobId }, ct));
    }

    /// <summary>
    /// Sets a job's final status and CompletedAt and writes the audit event of the close, in one transaction. A stop or
    /// error part-way writes neither, so the job stays active and the next pass closes it again. Compare-and-swap: only
    /// a VALIDATED or RUNNING job without a cancel request is closed, so a caller working from a stale job record cannot
    /// overwrite a final status or close a job whose cancel request arrived after it was read.
    /// </summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="status">A final <see cref="JobStatus"/> value (COMPLETED or COMPLETED_WITH_ISSUES).</param>
    /// <param name="eventType">The audit event type: JOB_ followed by the status, as the engine builds it.</param>
    /// <param name="detail">Audit detail (the request counts), truncated to 2000 characters.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>True when the job was closed and its event written; false when the job was no longer active or had a cancel request, with nothing written.</returns>
    public async Task<bool> CompleteJobAsync(long jobId, string status, string eventType, string detail, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var closed = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Job SET Status = @status, CompletedAt = SYSDATETIMEOFFSET()
WHERE JobId = @jobId AND Status IN ('VALIDATED','RUNNING') AND CancelRequested = 0",
            new { jobId, status }, ct, tx));
        if (closed != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        await cn.ExecuteAsync(Cmd("INSERT INTO mvr.AuditEvent (JobId, EventType, Detail) VALUES (@jobId, @eventType, @detail)",
            new { jobId, eventType, detail = MimAssistantClient.Truncate(detail, 2000) }, ct, tx));
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Sets mvr.Job.ResultsWritten and, when given, replaces ProcessingFilePath (the file moved when it was archived).</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="newProcessingPath">New file path, or null to keep the stored one.</param>
    /// <param name="ct">Cancels the database call.</param>
    public async Task MarkResultsWrittenAsync(long jobId, string? newProcessingPath, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Job SET ResultsWritten = 1, ProcessingFilePath = COALESCE(@newProcessingPath, ProcessingFilePath)
WHERE JobId = @jobId", new { jobId, newProcessingPath }, ct));
    }

    /// <summary>
    /// Flags an active job for cancellation and records who asked, in one statement. Returns 1 if the job was active.
    /// Operators need UPDATE on mvr.Job and INSERT on mvr.AuditEvent.
    /// </summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="requestedBy">Who asked (account name); truncated to 256 characters.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>1 when the job was VALIDATED or RUNNING and is now flagged (an audit row is written); 0 when not found or already final.</returns>
    public async Task<int> RequestCancelAsync(long jobId, string requestedBy, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd(@"
UPDATE mvr.Job SET CancelRequested = 1 WHERE JobId = @jobId AND Status IN ('VALIDATED','RUNNING');
DECLARE @n INT = @@ROWCOUNT;
IF @n = 1
    INSERT INTO mvr.AuditEvent (JobId, EventType, Detail) VALUES (@jobId, 'CANCEL_REQUESTED', N'Requested by ' + @requestedBy);
SELECT @n;", new { jobId, requestedBy = MimAssistantClient.Truncate(requestedBy, 256) }, ct));
    }

    /// <summary>
    /// Cancels everything not yet sent to MIM and writes the JOB_CANCELLED audit event. Already-submitted MIM jobs keep
    /// running (the API has no cancel).
    /// </summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the job was cancelled and its event written; false when the job was no longer VALIDATED or RUNNING, with nothing written.</returns>
    /// <remarks>
    /// One transaction: the job becomes CANCELLED, PENDING transfers become CANCELLED, PENDING and COPYING requests become
    /// CANCELLED, and the JOB_CANCELLED event is written. A stop or error part-way writes none of it, so the job stays
    /// active with its cancel request and the next pass cancels it again. Transfers already UNKNOWN or SUBMITTED are left
    /// as they are. Compare-and-swap: the job update comes first and only applies to a VALIDATED or RUNNING job; when it
    /// does not apply, the transfers and requests are not touched either, so a caller working from a stale job record
    /// cannot overwrite a final status.
    /// A cancelled request's message is "Job cancelled." followed by its existing message, so unlisted-series warnings
    /// already added by finished copies stay; the two are composed by <see cref="RequestMessage.WithFailureLead"/>.
    /// </remarks>
    public async Task<bool> CancelJobWorkAsync(long jobId, CancellationToken ct)
    {
        const string lead = "Job cancelled."; // also the whole message of a request without one (the UPDATE below)
        const string auditDetail = "Pending work cancelled. Transfers already submitted to MIM continue to completion and are still tracked.";
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var cancelled = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Job SET Status = 'CANCELLED', CompletedAt = SYSDATETIMEOFFSET()
WHERE JobId = @jobId AND Status IN ('VALIDATED','RUNNING')", new { jobId }, ct, tx));
        if (cancelled != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        var withMessage = await cn.QueryAsync<(long RequestPk, string Message)>(Cmd(@"
SELECT RequestPk, Message FROM mvr.Request WITH (UPDLOCK, ROWLOCK)
WHERE JobId = @jobId AND Status IN ('PENDING','COPYING') AND LEN(Message) > 0 ORDER BY RequestPk", new { jobId }, ct, tx));
        foreach (var (requestPk, message) in withMessage)
            await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Request SET Status = 'CANCELLED', Message = @message, UpdatedAt = SYSDATETIMEOFFSET()
WHERE RequestPk = @requestPk AND Status IN ('PENDING','COPYING')",
                new { requestPk, message = RequestMessage.WithFailureLead(lead, message, RequestMessage.MaxLength) }, ct, tx));
        await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'CANCELLED', CompletedAt = SYSDATETIMEOFFSET(), FailureReason = N'Cancelled before submission.'
WHERE JobId = @jobId AND Status = 'PENDING';
UPDATE mvr.Request SET Status = 'CANCELLED', Message = N'Job cancelled.', UpdatedAt = SYSDATETIMEOFFSET()
WHERE JobId = @jobId AND Status IN ('PENDING','COPYING');
INSERT INTO mvr.AuditEvent (JobId, EventType, Detail) VALUES (@jobId, 'JOB_CANCELLED', @auditDetail);", new { jobId, auditDetail }, ct, tx));
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Counts a job's requests that are not yet terminal (not COMPLETED, NO_MATCH, REVIEW_REQUIRED, FAILED or CANCELLED).</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The number of open requests; 0 means the job can be completed.</returns>
    public async Task<int> CountOpenRequestsAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT COUNT(1) FROM mvr.Request WHERE JobId = @jobId AND Status NOT IN @terminal",
            new { jobId, terminal = Ansi(TerminalRequest, 32) }, ct));
    }

    /// <summary>Counts a job's requests per status.</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Status text to count; statuses with no requests are absent.</returns>
    public async Task<Dictionary<string, int>> GetRequestStatusCountsAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        var rows = await cn.QueryAsync<(string Status, int N)>(Cmd(
            "SELECT Status, COUNT(1) AS N FROM mvr.Request WHERE JobId = @jobId GROUP BY Status", new { jobId }, ct));
        return rows.ToDictionary(r => r.Status, r => r.N);
    }

    // ---- Transfers ---------------------------------------------------------------------------

    /// <summary>
    /// Counts a job's warned copies: COPY transfers that are FINISHED and carry a FailureReason (the unlisted-series warning
    /// stored by the orchestrator). A copy shared by several requests is one transfer and counts once.
    /// </summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The number of warned copy transfers.</returns>
    public async Task<int> CountWarnedCopiesForJobAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT COUNT(1) FROM mvr.Transfer WHERE JobId = @jobId AND Kind = 'COPY' AND Status = 'FINISHED' AND FailureReason IS NOT NULL",
            new { jobId }, ct));
    }

    /// <summary>Counts transfers of one kind that are in flight (SUBMITTED or UNKNOWN), across all jobs. Used to enforce the global concurrency cap.</summary>
    /// <param name="kind">RETRIEVE or COPY.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The number of in-flight transfers.</returns>
    public async Task<int> CountActiveTransfersAsync(string kind, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT COUNT(1) FROM mvr.Transfer WHERE Kind = @kind AND Status IN @active", new { kind = Ansi(kind, 16), active = Ansi(ActiveTransfer, 16) }, ct));
    }

    /// <summary>Counts in-flight (SUBMITTED or UNKNOWN) transfers of one kind, grouped by job.</summary>
    /// <param name="kind">RETRIEVE or COPY.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Job id to count; jobs with none are absent.</returns>
    public async Task<Dictionary<long, int>> CountActiveTransfersByJobAsync(string kind, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        var rows = await cn.QueryAsync<(long JobId, int N)>(Cmd(
            "SELECT JobId, COUNT(1) AS N FROM mvr.Transfer WHERE Kind = @kind AND Status IN @active GROUP BY JobId",
            new { kind = Ansi(kind, 16), active = Ansi(ActiveTransfer, 16) }, ct));
        return rows.ToDictionary(r => r.JobId, r => r.N);
    }

    /// <summary>Counts a job's in-flight (SUBMITTED or UNKNOWN) transfers of any kind.</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The number of in-flight transfers.</returns>
    public async Task<int> CountActiveTransfersForJobAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd(
            "SELECT COUNT(1) FROM mvr.Transfer WHERE JobId = @jobId AND Status IN @active", new { jobId, active = Ansi(ActiveTransfer, 16) }, ct));
    }

    // Same predicate in the queue (before TOP), the serialized claim and adoption. An operation that might still
    // be running survives job cancellation and local failure. Use resolved locations, never user-provided aliases.
    // A missing location cannot establish that routes differ. Unknown UID coverage falls back to the patient.
    private const string NoOverlap = @"
AND NOT EXISTS (
    SELECT 1 FROM mvr.Transfer b JOIN mvr.Job bj ON bj.JobId = b.JobId
    WHERE b.TransferId <> t.TransferId
      AND (b.Status IN ('UNKNOWN','SUBMITTED') OR b.NeedsReview = 1)
      AND (
        -- Cross-kind operations can read, write or delete the same patient's staging data.
        -- One service/database is one MIM scope; distinct route strings do not prove isolation.
        (b.Kind <> t.Kind AND (
            NULLIF(LTRIM(RTRIM(t.Mrn)), '') IS NULL OR NULLIF(LTRIM(RTRIM(b.Mrn)), '') IS NULL
            OR UPPER(LTRIM(RTRIM(t.Mrn))) = UPPER(LTRIM(RTRIM(b.Mrn)))))
        OR
        (b.Kind = t.Kind AND t.Kind = 'RETRIEVE'
          AND (t.Mrn IS NULL OR b.Mrn IS NULL OR UPPER(t.Mrn) = UPPER(b.Mrn))
          AND (t.Modality IS NULL OR b.Modality IS NULL OR UPPER(t.Modality) = UPPER(b.Modality))
          AND (t.WindowStart IS NULL OR b.WindowEnd IS NULL OR t.WindowStart <= b.WindowEnd)
          AND (b.WindowStart IS NULL OR t.WindowEnd IS NULL OR b.WindowStart <= t.WindowEnd)
          AND NOT EXISTS (
              SELECT 1 WHERE JSON_VALUE(j.SourceLocationJson, '$.uniqueId') <> JSON_VALUE(bj.SourceLocationJson, '$.uniqueId')
                          OR JSON_VALUE(j.StagingLocationJson, '$.uniqueId') <> JSON_VALUE(bj.StagingLocationJson, '$.uniqueId')))
        OR
        (b.Kind = t.Kind AND t.Kind = 'COPY'
          AND NOT EXISTS (
              SELECT 1 WHERE JSON_VALUE(j.StagingListJson, '$.serverId') <> JSON_VALUE(bj.StagingListJson, '$.serverId')
                          OR JSON_VALUE(j.StagingListJson, '$.patientListName') <> JSON_VALUE(bj.StagingListJson, '$.patientListName'))
          AND (j.FinalOperation = 'MOVE' OR bj.FinalOperation = 'MOVE' OR NOT EXISTS (
              SELECT 1 WHERE JSON_VALUE(j.DestinationJson, '$.serverId') <> JSON_VALUE(bj.DestinationJson, '$.serverId')
                          OR JSON_VALUE(j.DestinationJson, '$.patientListName') <> JSON_VALUE(bj.DestinationJson, '$.patientListName')))
          AND (EXISTS (
              SELECT 1 FROM mvr.RequestSeries x JOIN mvr.RequestSeries y ON y.SeriesInstanceUid = x.SeriesInstanceUid
              WHERE x.CopyTransferId = t.TransferId AND y.CopyTransferId = b.TransferId)
            OR ((t.Mrn IS NULL OR b.Mrn IS NULL OR UPPER(t.Mrn) = UPPER(b.Mrn))
                AND (t.ExpectedSeriesCount IS NULL OR b.ExpectedSeriesCount IS NULL
                  OR (SELECT COUNT(DISTINCT SeriesInstanceUid) FROM mvr.RequestSeries WHERE CopyTransferId = t.TransferId) < t.ExpectedSeriesCount
                  OR (SELECT COUNT(DISTINCT SeriesInstanceUid) FROM mvr.RequestSeries WHERE CopyTransferId = b.TransferId) < b.ExpectedSeriesCount))))
      )
)
AND NOT EXISTS (
    SELECT 1 FROM mvr.TransferAttempt a
    JOIN mvr.TransferAttemptEvent e ON e.ClaimToken = a.ClaimToken
    WHERE e.EventType = 'OBSERVED' AND e.Outcome = 'Accepted'
      AND NOT EXISTS (
          SELECT 1 FROM mvr.TransferAttemptEvent d
          WHERE d.ClaimToken = a.ClaimToken AND d.EventType IN ('BOUND','REVIEW_RELEASED','LATE_ACK_RELEASED')
            AND d.EventId > e.EventId)
      AND (NULLIF(LTRIM(RTRIM(t.Mrn)), '') IS NULL OR NULLIF(LTRIM(RTRIM(a.Mrn)), '') IS NULL
           OR UPPER(LTRIM(RTRIM(t.Mrn))) = UPPER(LTRIM(RTRIM(a.Mrn))))
)";

    /// <summary>
    /// Reads PENDING transfers of a kind that may be submitted now: NextAttemptAt empty or past, and the job VALIDATED or RUNNING
    /// with no cancel request or overlapping transfer in flight or under review. Oldest job and transfer first.
    /// </summary>
    /// <param name="kind">RETRIEVE or COPY.</param>
    /// <param name="top">Maximum rows to return.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The due transfers, ordered by JobId then TransferId.</returns>
    public async Task<List<TransferRecord>> GetDuePendingTransfersAsync(string kind, int top, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<TransferRecord>(Cmd(@"
SELECT TOP (@top) t.*
FROM mvr.Transfer t JOIN mvr.Job j ON j.JobId = t.JobId
WHERE t.Kind = @kind AND t.Status = 'PENDING'
  AND (t.NextAttemptAt IS NULL OR t.NextAttemptAt <= SYSDATETIMEOFFSET())
  AND j.Status IN ('VALIDATED','RUNNING') AND j.CancelRequested = 0 AND t.NeedsReview = 0
" + NoOverlap + @"
ORDER BY t.JobId, t.TransferId", new { kind = Ansi(kind, 16), top }, ct))).ToList();
    }

    /// <summary>Reads all transfers with a status (for example SUBMITTED to poll, or UNKNOWN to reconcile).</summary>
    /// <param name="status">A <see cref="TransferStatus"/> value.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Matching transfers ordered by TransferId.</returns>
    public async Task<List<TransferRecord>> GetTransfersByStatusAsync(string status, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<TransferRecord>(Cmd(
            "SELECT * FROM mvr.Transfer WHERE Status = @status ORDER BY TransferId", new { status = Ansi(status, 16) }, ct))).ToList();
    }

    /// <summary>Reads UNKNOWN rows due for a decision by SQL time. Older claims without a deadline use the
    /// configured grace. Missing submission times go straight to review.</summary>
    internal async Task<List<TransferRecord>> GetDueUnknownTransfersAsync(int graceMinutes, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<TransferRecord>(Cmd(@"
SELECT * FROM mvr.Transfer WHERE Status = 'UNKNOWN'
  AND (SubmittedAt IS NULL OR COALESCE(ReconcileAt, DATEADD(MINUTE, @graceMinutes, SubmittedAt)) <= SYSDATETIMEOFFSET())
ORDER BY TransferId", new { graceMinutes }, ct))).ToList();
    }

    /// <summary>
    /// Records the attempt BEFORE the HTTP call, so a crash mid-call leaves the row UNKNOWN (reconciled, never blindly resent).
    /// Compare-and-swap: only a PENDING transfer whose job has no cancel request is claimed. The claim fails when the row
    /// was already claimed (e.g. by another engine instance working from a stale list) or cancelled; the caller must then
    /// NOT submit it.
    /// Returns the new claim token, or null when not claimed. Every later transition of this submission passes the token,
    /// so an instance holding an older claim (UNKNOWN -> PENDING -> re-claimed) cannot overwrite the newer one.
    /// </summary>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <param name="graceMinutes">Time until a recovery decision, fixed on this claim.</param>
    /// <param name="recoveryKey">Endpoint fingerprint in exclusive mode, otherwise null.</param>
    /// <param name="expectedPayloadJson">Body read by the dispatcher; refuse a claim if its bytes have changed.</param>
    /// <param name="endpointKey">Endpoint/timeout fingerprint recorded on every actual dispatch.</param>
    /// <returns>The new claim token, or null when the transfer was not claimed and must not be submitted.</returns>
    public async Task<Guid?> BeginSubmitAsync(long transferId, CancellationToken ct, int graceMinutes = 10, string? recoveryKey = null,
        string? expectedPayloadJson = null, string? endpointKey = null)
    {
        var claim = Guid.NewGuid();
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        // Two stale queues can point to different, overlapping rows. Serialize just this check and write, never HTTP.
        var n = await cn.ExecuteScalarAsync<int>(Cmd(@"
DECLARE @rc int;
EXEC @rc = sys.sp_getapplock @Resource = 'MimVnaRetrieval.Claim', @LockMode = 'Exclusive',
    @LockOwner = 'Transaction', @LockTimeout = 5000;
IF @rc < 0 THROW 51000, 'Could not serialize transfer claims.', 1;
DECLARE @now datetimeoffset = SYSDATETIMEOFFSET();
UPDATE t SET Status = 'UNKNOWN', Attempts = t.Attempts + 1, SubmittedAt = @now, ClaimToken = @claim,
    ReconcileAt = DATEADD(MINUTE, @graceMinutes, @now),
    RecoveryKey = CASE WHEN t.Kind = 'COPY' AND j.FinalOperation = 'COPY' THEN @recoveryKey END,
    NextAttemptAt = NULL, MimJobId = NULL, AdditionalMimJobIds = NULL, MimStatus = NULL
FROM mvr.Transfer t JOIN mvr.Job j ON j.JobId = t.JobId
WHERE t.TransferId = @transferId AND t.Status = 'PENDING' AND j.CancelRequested = 0
  AND j.Status IN ('VALIDATED','RUNNING') AND t.NeedsReview = 0
" + NoOverlap + @";
SELECT @@ROWCOUNT;", new { transferId, claim, graceMinutes, recoveryKey }, ct, tx));
        if (n != 1)
        {
            await tx.RollbackAsync(ct);
            return null;
        }
        var payload = await cn.QuerySingleAsync<string>(Cmd(
            "SELECT PayloadJson FROM mvr.Transfer WHERE TransferId = @transferId", new { transferId }, ct, tx));
        // A stale queue must not send payload bytes different from the armed intent.
        if (expectedPayloadJson is not null && !string.Equals(expectedPayloadJson, payload, StringComparison.Ordinal))
        {
            await tx.RollbackAsync(ct);
            return null;
        }
        var payloadHash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload));
        await cn.ExecuteAsync(Cmd(@"
INSERT INTO mvr.TransferAttempt (ClaimToken, TransferId, ArmedAt, PayloadSha256, EndpointKey, Mrn)
SELECT @claim, TransferId, SubmittedAt, @payloadHash, @endpointKey, Mrn FROM mvr.Transfer WHERE TransferId = @transferId",
            new { claim, transferId, payloadHash, endpointKey }, ct, tx));
        await tx.CommitAsync(ct);
        return claim;
    }

    /// <summary>Persists the response on the original armed attempt before updating the mutable transfer.
    /// A stale claim may still have been accepted; its evidence must never be attached to a newer claim.</summary>
    internal async Task RecordAttemptResponseAsync(Guid claim, TransferResult result, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        await cn.ExecuteAsync(Cmd(@"
DECLARE @rc int;
EXEC @rc = sys.sp_getapplock @Resource = 'MimVnaRetrieval.Claim', @LockMode = 'Exclusive',
    @LockOwner = 'Transaction', @LockTimeout = 5000;
IF @rc < 0 THROW 51000, 'Could not serialize transfer claims.', 1;
INSERT INTO mvr.TransferAttemptEvent (ClaimToken, EventType, Outcome, JobIds)
VALUES (@claim, 'OBSERVED', @outcome, @ids);
IF @outcome = 'Accepted'
    INSERT INTO mvr.TransferAttemptObservedJobId (MimJobId, ClaimToken)
    SELECT value, @claim FROM STRING_SPLIT(@ids, ',')",
            new { claim, outcome = result.Outcome.ToString(), ids = result.Outcome == TransferOutcome.Accepted
                ? string.Join(",", result.JobIds) : null }, ct, tx));
        await tx.CommitAsync(ct);
    }

    /// <summary>Returns a durable direct acknowledgement only for the same claim and endpoint.
    /// Used to repair a lost local projection without another POST or a history match.</summary>
    internal async Task<string[]> GetAcknowledgedAttemptIdsAsync(long transferId, Guid? claim, string endpointKey, CancellationToken ct)
    {
        if (!claim.HasValue) return [];
        await using var cn = await OpenAsync(ct);
        var ids = await cn.QuerySingleOrDefaultAsync<string>(Cmd(@"
SELECT e.JobIds FROM mvr.TransferAttempt a JOIN mvr.TransferAttemptEvent e ON e.ClaimToken = a.ClaimToken
WHERE a.TransferId = @transferId AND a.ClaimToken = @claim AND a.EndpointKey = @endpointKey
  AND e.EventType = 'OBSERVED' AND e.Outcome = 'Accepted'",
            new { transferId, claim, endpointKey }, ct));
        return ids is null ? [] : ids.Split(',');
    }

    /// <summary>Undo BeginSubmit when the request certainly never reached MIM (token or auth failure, or 429 throttling). Does not consume an attempt.</summary>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">The token from <see cref="BeginSubmitAsync"/>; the update only applies while the row is UNKNOWN with this token.</param>
    /// <param name="nextAttemptAt">Earliest time to submit again (the engine's submit pause).</param>
    /// <param name="reason">Stored in FailureReason.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the row was UNKNOWN with this claim and is PENDING again; false for a stale writer, with nothing changed.</returns>
    /// <remarks>Sets the row back to PENDING and decrements Attempts (not below 0). Does nothing if the claim no longer matches.</remarks>
    public async Task<bool> RevertSubmitAsync(long transferId, Guid? claim, DateTimeOffset nextAttemptAt, string reason, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'PENDING', Attempts = CASE WHEN Attempts > 0 THEN Attempts - 1 ELSE 0 END,
    SubmittedAt = NULL, ReconcileAt = NULL, RecoveryKey = NULL, NextAttemptAt = @nextAttemptAt, FailureReason = @reason
WHERE TransferId = @transferId AND Status = 'UNKNOWN' AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))", new { transferId, claim, nextAttemptAt, reason }, ct)) == 1;
    }

    /// <summary>UNKNOWN -> SUBMITTED. Returns false if the row is no longer UNKNOWN (a stale writer).</summary>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token from <see cref="BeginSubmitAsync"/>; must still match.</param>
    /// <param name="mimJobId">First MIM job ID.</param>
    /// <param name="additional">Further job IDs, comma separated, or null.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the row was UNKNOWN with this claim and is now SUBMITTED (FailureReason cleared); false for a stale writer.</returns>
    /// <remarks>The registry makes the transaction fail if another transfer already holds any of these IDs.</remarks>
    public Task<bool> MarkSubmittedAsync(long transferId, Guid? claim, string mimJobId, string? additional, CancellationToken ct) =>
        RecordJobIdsAsync(null, transferId, claim, mimJobId, additional, null, ct);

    /// <summary>
    /// UNKNOWN -> SUBMITTED for a transfer that adopts MIM job(s) found by reconciliation, with a RECONCILED audit event, in
    /// one transaction: the guarded mark (as <see cref="MarkSubmittedAsync"/> does it) and the audit row. A stop or error
    /// part-way writes neither, so the transfer stays UNKNOWN and the next reconciliation pass adopts the job(s) again.
    /// </summary>
    /// <param name="jobId">The transfer's job, stored on the audit event.</param>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token from <see cref="BeginSubmitAsync"/>; must still match.</param>
    /// <param name="mimJobId">First adopted MIM job ID.</param>
    /// <param name="additional">Further job IDs, comma separated, or null.</param>
    /// <param name="auditDetail">Detail of the RECONCILED event, truncated to 2000 characters.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>True when the row was UNKNOWN with this claim, is now SUBMITTED and the event was written; false for a stale writer, with nothing written.</returns>
    /// <remarks>The registry makes the transaction fail if another transfer already holds any of these IDs; nothing is written then.</remarks>
    public Task<bool> MarkReconciledWithAuditAsync(long jobId, long transferId, Guid? claim, string mimJobId, string? additional,
        string auditDetail, CancellationToken ct) =>
        RecordJobIdsAsync(jobId, transferId, claim, mimJobId, additional, auditDetail, ct);

    private async Task<bool> RecordJobIdsAsync(long? jobId, long transferId, Guid? claim, string mimJobId, string? additional,
        string? auditDetail, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var marked = await cn.ExecuteAsync(Cmd(@"
DECLARE @rc int;
EXEC @rc = sys.sp_getapplock @Resource = 'MimVnaRetrieval.Claim', @LockMode = 'Exclusive',
    @LockOwner = 'Transaction', @LockTimeout = 5000;
IF @rc < 0 THROW 51000, 'Could not serialize transfer claims.', 1;
UPDATE t SET Status = 'SUBMITTED', MimJobId = @mimJobId, AdditionalMimJobIds = @additional, FailureReason = NULL
FROM mvr.Transfer t JOIN mvr.Job j ON j.JobId = t.JobId
WHERE t.TransferId = @transferId AND t.Status = 'UNKNOWN' AND (t.ClaimToken = @claim OR (t.ClaimToken IS NULL AND @claim IS NULL))"
            + (auditDetail is null ? "" : " AND j.JobId = @jobId AND j.CancelRequested = 0 AND j.Status IN ('RUNNING','VALIDATED') " + NoOverlap),
            new { jobId, transferId, claim, mimJobId, additional }, ct, tx));
        if (marked != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        // A receipt belongs to the original armed body, not an edited transfer under the same token.
        var armedHash = await cn.QuerySingleOrDefaultAsync<byte[]>(Cmd(
            "SELECT PayloadSha256 FROM mvr.TransferAttempt WHERE ClaimToken = @claim", new { claim }, ct, tx));
        if (armedHash is not null)
        {
            var payload = await cn.QuerySingleAsync<string>(Cmd(
                "SELECT PayloadJson FROM mvr.Transfer WHERE TransferId = @transferId", new { transferId }, ct, tx));
            if (!armedHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload))))
            {
                await tx.RollbackAsync(ct);
                return false;
            }
        }
        // A response journaled for another claim is not available for adoption, even before projection.
        var ids = additional is null ? mimJobId : mimJobId + "," + additional;
        var observedIds = await cn.QuerySingleOrDefaultAsync<string>(Cmd(@"
SELECT JobIds FROM mvr.TransferAttemptEvent WHERE ClaimToken = @claim AND EventType = 'OBSERVED' AND Outcome = 'Accepted'",
            new { claim }, ct, tx));
        if (observedIds is not null && (auditDetail is not null || !string.Equals(observedIds, ids, StringComparison.Ordinal)))
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        await cn.ExecuteAsync(Cmd(@"
IF EXISTS (
    SELECT 1 FROM STRING_SPLIT(@ids, ',') requested
    JOIN mvr.TransferAttemptObservedJobId observed
      ON observed.MimJobId = requested.value COLLATE Latin1_General_100_CI_AS
    WHERE @claim IS NULL OR observed.ClaimToken <> @claim)
    THROW 51004, 'A MIM job ID was observed on another attempt.', 1;",
            new { ids, claim }, ct, tx));
        // Reserve every ID atomically, including collisions between a primary and a secondary or two secondaries.
        await cn.ExecuteAsync(Cmd(@"
INSERT INTO mvr.TransferJobId (MimJobId, TransferId)
SELECT value, @transferId FROM STRING_SPLIT(@ids, ',')",
            new { transferId, ids }, ct, tx));
        await cn.ExecuteAsync(Cmd(@"
INSERT INTO mvr.TransferAttemptEvent (ClaimToken, EventType, Outcome, JobIds)
SELECT ClaimToken, 'BOUND', @provenance, @ids FROM mvr.TransferAttempt WHERE ClaimToken = @claim",
            new { claim, provenance = auditDetail is null ? "Direct" : "Exclusive", ids }, ct, tx));
        if (auditDetail is not null)
            await cn.ExecuteAsync(Cmd(
                "INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, 'RECONCILED', @detail)",
                new { jobId, transferId, detail = MimAssistantClient.Truncate(auditDetail, 2000) }, ct, tx));
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Records the MIM job status seen on a poll and sets LastCheckedAt. Unconditional: no status or claim check.</summary>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="mimStatus">MIM status text seen; stored as MimStatus.</param>
    /// <param name="ct">Cancels the database call.</param>
    public async Task MarkCheckedAsync(long transferId, string? mimStatus, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await cn.ExecuteAsync(Cmd(
            "UPDATE mvr.Transfer SET MimStatus = @mimStatus, LastCheckedAt = SYSDATETIMEOFFSET() WHERE TransferId = @transferId",
            new { transferId, mimStatus }, ct));
    }

    /// <summary>
    /// In-flight (UNKNOWN or SUBMITTED) -> terminal. Never overwrites a PENDING or already-terminal row.
    /// Returns false if the row was not in flight (a stale writer).
    /// </summary>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token the caller holds (from <see cref="BeginSubmitAsync"/>); must match the row's token.</param>
    /// <param name="status">The final <see cref="TransferStatus"/> (FINISHED, NO_SERIES or FAILED).</param>
    /// <param name="mimStatus">MIM status to store; null keeps the stored MimStatus.</param>
    /// <param name="seriesCount">Series moved or found, stored as SeriesCount; null when unknown.</param>
    /// <param name="failure">Reason text, truncated to 2000 characters; null for none.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the row was UNKNOWN or SUBMITTED with this claim and is now terminal (CompletedAt and LastCheckedAt set); false for a stale writer.</returns>
    public async Task<bool> MarkTerminalAsync(long transferId, Guid? claim, string status, string? mimStatus, int? seriesCount, string? failure, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = @status, MimStatus = COALESCE(@mimStatus, MimStatus), SeriesCount = @seriesCount,
    FailureReason = @failure, CompletedAt = SYSDATETIMEOFFSET(), LastCheckedAt = SYSDATETIMEOFFSET()
WHERE TransferId = @transferId AND Status IN ('UNKNOWN', 'SUBMITTED') AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))",
            new { transferId, claim, status, mimStatus, seriesCount, failure = MimAssistantClient.Truncate(failure, 2000) }, ct)) == 1;
    }

    /// <summary>UNKNOWN -> PENDING for a later retry. Returns false if the row is no longer UNKNOWN (a stale writer).</summary>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token from <see cref="BeginSubmitAsync"/>; must still match.</param>
    /// <param name="nextAttemptAt">Earliest time to submit again.</param>
    /// <param name="reason">Stored in FailureReason.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the row was UNKNOWN with this claim and is PENDING again; false for a stale writer. Attempts is not reduced.</returns>
    public async Task<bool> RequeueAsync(long transferId, Guid? claim, DateTimeOffset nextAttemptAt, string reason, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'PENDING', NextAttemptAt = @nextAttemptAt, FailureReason = @reason
WHERE TransferId = @transferId AND Status = 'UNKNOWN' AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))", new { transferId, claim, nextAttemptAt, reason }, ct)) == 1;
    }

    /// <summary>Checks the unique registry covering all primary and additional MIM job IDs.</summary>
    /// <param name="mimJobId">MIM job ID to look for.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when a transfer already records the ID.</returns>
    public async Task<bool> IsMimJobIdKnownAsync(string mimJobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd(@"
SELECT CASE WHEN EXISTS (SELECT 1 FROM mvr.TransferJobId WHERE MimJobId = @mimJobId)
    OR EXISTS (SELECT 1 FROM mvr.TransferAttemptObservedJobId WHERE MimJobId = @mimJobId)
    THEN 1 ELSE 0 END",
            new { mimJobId = Ansi(mimJobId, 64) }, ct)) > 0;
    }

    /// <summary>
    /// Finishes a RETRIEVE whose MIM jobs all FINISHED, in one transaction: the guarded in-flight -> FINISHED mark (as
    /// <see cref="MarkTerminalAsync"/> does it, MimStatus FINISHED) first, then the series MIM reported. A refused mark
    /// writes nothing, so no series are stored for a transfer another writer settled or claimed. A stop or error part-way
    /// writes neither, so the transfer stays SUBMITTED and the next poll settles it again. A series already stored for the
    /// transfer is skipped.
    /// </summary>
    /// <param name="transferId">The RETRIEVE transfer; also written into each record's TransferId.</param>
    /// <param name="claim">Claim token the caller holds; must match the row's token, as for <see cref="MarkTerminalAsync"/>.</param>
    /// <param name="seriesCount">Series MIM listed, stored as SeriesCount.</param>
    /// <param name="series">Series to insert into mvr.RetrievedSeries.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>True when the transfer was UNKNOWN or SUBMITTED with this claim, is now FINISHED and its series are stored; false for a stale writer, with nothing written.</returns>
    public async Task<bool> FinishRetrievalAsync(long transferId, Guid? claim, int seriesCount, IEnumerable<SeriesRecord> series, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var marked = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'FINISHED', MimStatus = 'FINISHED', SeriesCount = @seriesCount,
    FailureReason = NULL, CompletedAt = SYSDATETIMEOFFSET(), LastCheckedAt = SYSDATETIMEOFFSET()
WHERE TransferId = @transferId AND Status IN ('UNKNOWN', 'SUBMITTED') AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))",
            new { transferId, claim, seriesCount }, ct, tx));
        if (marked != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        foreach (var s in series)
        {
            s.TransferId = transferId;
            await cn.ExecuteAsync(Cmd(@"
IF NOT EXISTS (SELECT 1 FROM mvr.RetrievedSeries WHERE TransferId = @TransferId AND SeriesInstanceUid = @SeriesInstanceUid)
INSERT INTO mvr.RetrievedSeries (TransferId, SeriesInstanceUid, StudyInstanceUid, StudyDate, StudyDateTime, Modality,
    StudyDescription, SeriesDescription, PatientId)
VALUES (@TransferId, @SeriesInstanceUid, @StudyInstanceUid, @StudyDate, @StudyDateTime, @Modality,
    @StudyDescription, @SeriesDescription, @PatientId);", s, ct, tx));
        }
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Reads the series a COPY transfer is meant to move (mvr.RequestSeries.CopyTransferId): one row per request and series,
    /// because requests of a job that select the same series share one transfer.
    /// </summary>
    /// <param name="copyTransferId">The COPY transfer.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The rows; Modality may be null. Distinct SeriesInstanceUIDs give the series the transfer moves.</returns>
    public async Task<List<CopySeriesRow>> GetCopySeriesAsync(long copyTransferId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<CopySeriesRow>(Cmd(
            "SELECT RequestPk, SeriesInstanceUid, Modality FROM mvr.RequestSeries WHERE CopyTransferId = @copyTransferId",
            new { copyTransferId }, ct))).ToList();
    }

    /// <summary>
    /// Finishes a COPY whose job history lists only some of its series, in one transaction: the in-flight -> FINISHED mark
    /// with the warning as FailureReason (the warned-copy signal <see cref="CountWarnedCopiesForJobAsync"/> counts), the
    /// COPY_SERIES_UNLISTED audit event, and each request's warning. A stop or error part-way writes none of them, so the
    /// transfer stays SUBMITTED and the next poll settles it again. Each warning goes through <see cref="RequestMessage.Append"/>
    /// (space-separated while it fits, one summary once it would pass <see cref="RequestMessage.MaxLength"/>), leaving the
    /// request's status unchanged; the message is read under an update lock, composed in C# and written back. The main
    /// guarantee that no append is lost is the engine lock: one tick runs at a time and only the engine writes a request's
    /// Message. The row lock is a second guard. Requests are written in RequestPk order.
    /// </summary>
    /// <param name="jobId">The transfer's job, stored on the audit event.</param>
    /// <param name="transferId">The COPY transfer.</param>
    /// <param name="claim">Claim token the caller holds; must match the row's token, as for <see cref="MarkTerminalAsync"/>.</param>
    /// <param name="seriesCount">Requested series the job history lists, stored as SeriesCount.</param>
    /// <param name="warning">The transfer's warning (from <see cref="RequestMessage.UnlistedWarning"/>): FailureReason and audit detail, each truncated to 2000 characters.</param>
    /// <param name="requestWarnings">Per request, the warning sentence to add to its message. A request that does not exist is skipped.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>True when the transfer was UNKNOWN or SUBMITTED with this claim and everything was written; false for a stale writer, with nothing written.</returns>
    public async Task<bool> FinishWarnedCopyAsync(long jobId, long transferId, Guid? claim, int seriesCount, string warning,
        IEnumerable<(long RequestPk, string Text)> requestWarnings, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var reason = MimAssistantClient.Truncate(warning, 2000);
        var marked = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'FINISHED', MimStatus = 'FINISHED', SeriesCount = @seriesCount,
    FailureReason = @reason, CompletedAt = SYSDATETIMEOFFSET(), LastCheckedAt = SYSDATETIMEOFFSET()
WHERE TransferId = @transferId AND Status IN ('UNKNOWN', 'SUBMITTED') AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))",
            new { transferId, claim, seriesCount, reason }, ct, tx));
        if (marked != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        await cn.ExecuteAsync(Cmd(@"
INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, 'COPY_SERIES_UNLISTED', @reason)",
            new { jobId, transferId, reason }, ct, tx));
        foreach (var (requestPk, text) in requestWarnings.OrderBy(w => w.RequestPk))
        {
            var rows = (await cn.QueryAsync<string?>(Cmd(
                "SELECT Message FROM mvr.Request WITH (UPDLOCK, ROWLOCK) WHERE RequestPk = @requestPk", new { requestPk }, ct, tx))).ToList();
            if (rows.Count == 0) continue;
            await cn.ExecuteAsync(Cmd(
                "UPDATE mvr.Request SET Message = @message, UpdatedAt = SYSDATETIMEOFFSET() WHERE RequestPk = @requestPk",
                new { requestPk, message = RequestMessage.Append(rows[0], text, RequestMessage.MaxLength) }, ct, tx));
        }
        await tx.CommitAsync(ct);
        return true;
    }

    // The event type stays a literal inside each INSERT so that the audit-event documentation test finds it in the source.
    private const string InsertTransferFailedSql =
        "INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, 'TRANSFER_FAILED', @detail)";
    private const string InsertTransferStalledSql =
        "INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, 'TRANSFER_STALLED', @detail)";

    /// <summary>Closes only an unresolved UNKNOWN claim and audits it atomically. A late acknowledgement that
    /// already moved this same claim to SUBMITTED wins. The flag continues to block overlapping claims.</summary>
    internal async Task<bool> RequireReviewAsync(long jobId, long transferId, Guid? claim, CancellationToken ct)
    {
        const string detail = "Submission outcome unknown. No automatic retry. Verify in MIM before releasing overlapping transfers.";
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var marked = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'FAILED', NeedsReview = 1, FailureReason = @detail,
    CompletedAt = SYSDATETIMEOFFSET(), LastCheckedAt = SYSDATETIMEOFFSET()
WHERE TransferId = @transferId AND JobId = @jobId AND Status = 'UNKNOWN'
    AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))",
            new { jobId, transferId, claim, detail }, ct, tx));
        if (marked == 1)
            await cn.ExecuteAsync(Cmd(InsertTransferFailedSql, new { jobId, transferId, detail }, ct, tx));
        await tx.CommitAsync(ct);
        return marked == 1;
    }

    /// <summary>
    /// Fails an in-flight transfer and writes its TRANSFER_FAILED audit event in one transaction: the guarded
    /// in-flight -> FAILED mark (as <see cref="MarkTerminalAsync"/> does it) and the audit row. A stop or error part-way
    /// writes neither, so the transfer stays in flight and the next pass settles it again.
    /// </summary>
    /// <param name="jobId">The transfer's job, stored on the audit event.</param>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token the caller holds; must match the row's token, as for <see cref="MarkTerminalAsync"/>.</param>
    /// <param name="mimStatus">MIM's status text; null keeps the stored value.</param>
    /// <param name="seriesCount">Series count to store; null stores NULL.</param>
    /// <param name="reason">FailureReason and audit detail, each truncated to 2000 characters.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>True when the transfer was UNKNOWN or SUBMITTED with this claim and both rows were written; false for a stale writer, with nothing written.</returns>
    public Task<bool> FailTransferWithAuditAsync(long jobId, long transferId, Guid? claim, string? mimStatus, int? seriesCount,
        string reason, CancellationToken ct) =>
        FailWithAuditAsync(InsertTransferFailedSql, jobId, transferId, claim, mimStatus, seriesCount, reason, false, ct);

    /// <summary>
    /// Fails an in-flight transfer that passed its stall limit and writes its TRANSFER_STALLED audit event in one
    /// transaction. The same as <see cref="FailTransferWithAuditAsync"/> apart from the event type; no series count is stored.
    /// </summary>
    /// <param name="jobId">The transfer's job, stored on the audit event.</param>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token the caller holds; must match the row's token, as for <see cref="MarkTerminalAsync"/>.</param>
    /// <param name="mimStatus">MIM's status text; null keeps the stored value.</param>
    /// <param name="reason">FailureReason and audit detail, each truncated to 2000 characters.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>True when the transfer was UNKNOWN or SUBMITTED with this claim and both rows were written; false for a stale writer, with nothing written.</returns>
    public Task<bool> FailStalledTransferWithAuditAsync(long jobId, long transferId, Guid? claim, string? mimStatus, string reason,
        CancellationToken ct) =>
        FailWithAuditAsync(InsertTransferStalledSql, jobId, transferId, claim, mimStatus, null, reason, true, ct);

    /// <summary>
    /// UNKNOWN -> PENDING for a later retry, with a RESUBMIT audit event, in one transaction: the guarded requeue (as
    /// <see cref="RequeueAsync"/> does it) and the audit row. A stop or error part-way writes neither, so the transfer
    /// stays UNKNOWN and the next reconciliation pass decides again.
    /// </summary>
    /// <param name="jobId">The transfer's job, stored on the audit event.</param>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token from <see cref="BeginSubmitAsync"/>; must still match.</param>
    /// <param name="nextAttemptAt">Earliest time to submit again.</param>
    /// <param name="reason">Stored in FailureReason.</param>
    /// <param name="auditDetail">Detail of the RESUBMIT event, truncated to 2000 characters.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>True when the row was UNKNOWN with this claim, is PENDING again and the event was written; false for a stale writer, with nothing written. Attempts is not reduced.</returns>
    public async Task<bool> RequeueWithAuditAsync(long jobId, long transferId, Guid? claim, DateTimeOffset nextAttemptAt, string reason,
        string auditDetail, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var requeued = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'PENDING', NextAttemptAt = @nextAttemptAt, FailureReason = @reason
WHERE TransferId = @transferId AND Status = 'UNKNOWN' AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))",
            new { transferId, claim, nextAttemptAt, reason }, ct, tx));
        if (requeued != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        await cn.ExecuteAsync(Cmd(
            "INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, 'RESUBMIT', @detail)",
            new { jobId, transferId, detail = MimAssistantClient.Truncate(auditDetail, 2000) }, ct, tx));
        await tx.CommitAsync(ct);
        return true;
    }

    private const string InsertTransferRejectedSql =
        "INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, 'TRANSFER_REJECTED', @detail)";
    private const string InsertJobIdConflictSql =
        "INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, 'MIM_JOB_ID_CONFLICT', @detail)";

    /// <summary>
    /// Fails an in-flight transfer whose POST MIM rejected, then writes its TRANSFER_REJECTED audit event, in one SQL batch
    /// but deliberately not in one transaction. MIM has answered, so the FAILED mark must never be undone: the mark commits
    /// first and a failed audit insert leaves the transfer FAILED without the event (the reason is still in FailureReason).
    /// </summary>
    /// <param name="jobId">The transfer's job, stored on the audit event.</param>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token the caller holds; must match the row's token, as for <see cref="MarkTerminalAsync"/>.</param>
    /// <param name="reason">FailureReason and audit detail, each truncated to 2000 characters.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the transfer was UNKNOWN with this claim and is now FAILED with its event; false for a stale writer, with nothing written.</returns>
    public Task<bool> FailRejectedTransferThenAuditAsync(long jobId, long transferId, Guid? claim, string reason, CancellationToken ct) =>
        FailThenAuditAsync(InsertTransferRejectedSql, jobId, transferId, claim, reason, false, ct);

    /// <summary>
    /// Fails an in-flight transfer for which MIM returned a job ID another transfer already tracks, then writes its
    /// MIM_JOB_ID_CONFLICT audit event. The same as <see cref="FailRejectedTransferThenAuditAsync"/> apart from the event
    /// type and the persistent block on overlapping submissions until manual review.
    /// </summary>
    /// <param name="jobId">The transfer's job, stored on the audit event.</param>
    /// <param name="transferId">mvr.Transfer.TransferId.</param>
    /// <param name="claim">Claim token the caller holds; must match the row's token, as for <see cref="MarkTerminalAsync"/>.</param>
    /// <param name="reason">FailureReason and audit detail, each truncated to 2000 characters.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the transfer was UNKNOWN with this claim and is now FAILED with its event; false for a stale writer, with nothing written.</returns>
    public Task<bool> FailConflictingTransferThenAuditAsync(long jobId, long transferId, Guid? claim, string reason, CancellationToken ct) =>
        FailThenAuditAsync(InsertJobIdConflictSql, jobId, transferId, claim, reason, true, ct);

    // No transaction on purpose: each statement commits on its own, so the audit insert cannot roll the FAILED mark back.
    private async Task<bool> FailThenAuditAsync(string insertAuditSql, long jobId, long transferId, Guid? claim, string reason,
        bool conflict, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteScalarAsync<int>(Cmd($@"
UPDATE mvr.Transfer SET Status = 'FAILED', SeriesCount = NULL, FailureReason = @detail, NeedsReview = @conflict,
    CompletedAt = SYSDATETIMEOFFSET(), LastCheckedAt = SYSDATETIMEOFFSET()
WHERE TransferId = @transferId AND Status = 'UNKNOWN' AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL));
DECLARE @n INT = @@ROWCOUNT;
IF @n = 1
    {insertAuditSql};
SELECT @n;", new { jobId, transferId, claim, conflict,
            detail = MimAssistantClient.Truncate(reason, 2000) }, ct)) == 1;
    }

    private async Task<bool> FailWithAuditAsync(string insertAuditSql, long jobId, long transferId, Guid? claim, string? mimStatus,
        int? seriesCount, string reason, bool stalled, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);
        var detail = MimAssistantClient.Truncate(reason, 2000);
        var marked = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Transfer SET Status = 'FAILED', MimStatus = COALESCE(@mimStatus, MimStatus), SeriesCount = @seriesCount,
    NeedsReview = @stalled, FailureReason = @detail, CompletedAt = SYSDATETIMEOFFSET(), LastCheckedAt = SYSDATETIMEOFFSET()
WHERE TransferId = @transferId AND Status IN ('UNKNOWN', 'SUBMITTED') AND (ClaimToken = @claim OR (ClaimToken IS NULL AND @claim IS NULL))",
            new { transferId, claim, mimStatus, seriesCount, detail, stalled }, ct, tx));
        if (marked != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        await cn.ExecuteAsync(Cmd(insertAuditSql, new { jobId, transferId, detail }, ct, tx));
        await tx.CommitAsync(ct);
        return true;
    }

    // ---- Requests / selection ----------------------------------------------------------------

    /// <summary>
    /// Reads PENDING requests whose retrievals have all ended (each linked transfer is FINISHED, NO_SERIES, FAILED or CANCELLED) and
    /// whose job is VALIDATED or RUNNING without a cancel request. A request with no linked retrieval also counts as ready.
    /// </summary>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>The requests ready for selection, ordered by job and line number.</returns>
    public async Task<List<RequestRecord>> GetRequestsReadyForSelectionAsync(CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<RequestRecord>(Cmd(@"
SELECT r.*
FROM mvr.Request r JOIN mvr.Job j ON j.JobId = r.JobId
WHERE r.Status = 'PENDING' AND j.Status IN ('VALIDATED','RUNNING') AND j.CancelRequested = 0
  AND NOT EXISTS (SELECT 1 FROM mvr.RequestRetrieval rr JOIN mvr.Transfer t ON t.TransferId = rr.TransferId
                  WHERE rr.RequestPk = r.RequestPk AND t.Status NOT IN ('FINISHED','NO_SERIES','FAILED','CANCELLED'))
ORDER BY r.JobId, r.LineNumber", null, ct))).ToList();
    }

    /// <summary>Reads the status and failure reason of each retrieval transfer linked to a request.</summary>
    /// <param name="requestPk">mvr.Request.RequestPk.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>One entry per linked RETRIEVE transfer.</returns>
    public async Task<List<StatusReason>> GetRetrievalStatesForRequestAsync(long requestPk, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<StatusReason>(Cmd(@"
SELECT t.Status, t.FailureReason FROM mvr.RequestRetrieval rr JOIN mvr.Transfer t ON t.TransferId = rr.TransferId
WHERE rr.RequestPk = @requestPk", new { requestPk }, ct))).ToList();
    }

    /// <summary>Reads the retrieved series available to a request, through its linked retrieval transfers.</summary>
    /// <param name="requestPk">mvr.Request.RequestPk.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Series from mvr.RetrievedSeries; the same series can appear more than once when several retrievals overlap.</returns>
    public async Task<List<SeriesRecord>> GetSeriesForRequestAsync(long requestPk, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<SeriesRecord>(Cmd(@"
SELECT s.* FROM mvr.RetrievedSeries s JOIN mvr.RequestRetrieval rr ON rr.TransferId = s.TransferId
WHERE rr.RequestPk = @requestPk", new { requestPk }, ct))).ToList();
    }

    /// <summary>
    /// Finds series of a job that already have a COPY transfer that has not failed or been cancelled, so selection does not queue
    /// the same series again.
    /// </summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Series UID to the COPY transfer id; when a UID appears more than once an arbitrary one of its transfers wins (the query has no ORDER BY).</returns>
    public async Task<Dictionary<string, long>> GetQueuedCopyUidsAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        var rows = await cn.QueryAsync<UidTransfer>(Cmd(@"
SELECT rs.SeriesInstanceUid, rs.CopyTransferId
FROM mvr.RequestSeries rs JOIN mvr.Transfer t ON t.TransferId = rs.CopyTransferId
WHERE t.JobId = @jobId AND t.Status NOT IN ('FAILED','CANCELLED')", new { jobId }, ct));
        var map = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var r in rows) map.TryAdd(r.SeriesInstanceUid, r.CopyTransferId);
        return map;
    }

    /// <summary>
    /// Saves the result of selecting series for one request, in one transaction: sets the request's Status, Message,
    /// MatchedStudyCount and SelectedSeriesCount, then inserts a COPY transfer (PENDING) per new copy and one mvr.RequestSeries row
    /// per decision (skipped if already stored). The request update comes first and applies only while the request is still
    /// PENDING (compare-and-swap); when it does not apply, the transaction is rolled back and nothing is written.
    /// </summary>
    /// <param name="request">The request being decided.</param>
    /// <param name="outcome">The selection result: new request status, message, matched study count and per-series decisions.</param>
    /// <param name="newCopies">COPY transfers to create for selected series not yet queued.</param>
    /// <param name="alreadyQueued">Series UID to existing COPY transfer id, so already-queued series point at their existing transfer.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the selection was saved; false when the request was no longer PENDING, and nothing was written.</returns>
    public async Task<bool> SaveSelectionAsync(RequestRecord request, SelectionOutcome outcome, IReadOnlyList<NewCopy> newCopies,
                                         IReadOnlyDictionary<string, long> alreadyQueued, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await using var tx = (SqlTransaction)await cn.BeginTransactionAsync(ct);

        var saved = await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Request SET Status = @Status, Message = @Message, MatchedStudyCount = @Matched,
    SelectedSeriesCount = @Selected, UpdatedAt = SYSDATETIMEOFFSET()
WHERE RequestPk = @RequestPk AND Status = 'PENDING'",
            new
            {
                request.RequestPk, outcome.Status, outcome.Message, Matched = outcome.MatchedStudies,
                Selected = outcome.Decisions.Count(x => x.Selected)
            }, ct, tx));
        if (saved != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }

        var transferByUid = new Dictionary<string, long>(alreadyQueued, StringComparer.Ordinal);
        foreach (var copy in newCopies)
        {
            var transferId = await cn.ExecuteScalarAsync<long>(Cmd(@"
INSERT INTO mvr.Transfer (JobId, Kind, RequestPk, Mrn, Status, PayloadJson, ExpectedSeriesCount)
OUTPUT INSERTED.TransferId
VALUES (@JobId, 'COPY', @RequestPk, @Mrn, 'PENDING', @PayloadJson, @Expected);",
                new { request.JobId, request.RequestPk, request.Mrn, copy.PayloadJson, Expected = copy.SeriesUids.Count }, ct, tx));
            foreach (var uid in copy.SeriesUids) transferByUid[uid] = transferId;
        }

        foreach (var d in outcome.Decisions)
        {
            long? copyId = d.Selected && transferByUid.TryGetValue(d.Series.SeriesInstanceUid, out var id) ? id : null;
            await cn.ExecuteAsync(Cmd(@"
IF NOT EXISTS (SELECT 1 FROM mvr.RequestSeries WHERE RequestPk = @RequestPk AND SeriesInstanceUid = @SeriesInstanceUid)
INSERT INTO mvr.RequestSeries (RequestPk, SeriesInstanceUid, StudyInstanceUid, StudyDate, Modality, StudyDescription,
    SeriesDescription, Selected, Reason, CopyTransferId)
VALUES (@RequestPk, @SeriesInstanceUid, @StudyInstanceUid, @StudyDate, @Modality, @StudyDescription,
    @SeriesDescription, @Selected, @Reason, @CopyTransferId);",
                new
                {
                    request.RequestPk, d.Series.SeriesInstanceUid, d.Series.StudyInstanceUid, d.Series.StudyDate,
                    d.Series.Modality, d.Series.StudyDescription, d.Series.SeriesDescription,
                    d.Selected, d.Reason, CopyTransferId = copyId
                }, ct, tx));
        }

        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Sets a request's status and message and stamps UpdatedAt, only while the request still has the status the caller read
    /// (compare-and-swap), so a caller working from a stale record cannot overwrite a status another writer set meanwhile.
    /// </summary>
    /// <param name="requestPk">mvr.Request.RequestPk.</param>
    /// <param name="fromStatus">The <see cref="RequestStatus"/> the caller read; the update applies only while the request still has it.</param>
    /// <param name="status">A <see cref="RequestStatus"/> value.</param>
    /// <param name="message">Explanation, truncated to 1000 characters; null clears it.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>True when the request was updated; false when it no longer had <paramref name="fromStatus"/>, and nothing was written.</returns>
    public async Task<bool> SetRequestStatusAsync(long requestPk, string fromStatus, string status, string? message, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return await cn.ExecuteAsync(Cmd(@"
UPDATE mvr.Request SET Status = @status, Message = @message, UpdatedAt = SYSDATETIMEOFFSET()
WHERE RequestPk = @requestPk AND Status = @fromStatus",
            new { requestPk, fromStatus = Ansi(fromStatus, 32), status, message = MimAssistantClient.Truncate(message, 1000) }, ct)) == 1;
    }

    /// <summary>Reads all requests with a status.</summary>
    /// <param name="status">A <see cref="RequestStatus"/> value.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Matching requests ordered by RequestPk.</returns>
    public async Task<List<RequestRecord>> GetRequestsByStatusAsync(string status, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<RequestRecord>(Cmd("SELECT * FROM mvr.Request WHERE Status = @status ORDER BY RequestPk", new { status = Ansi(status, 32) }, ct))).ToList();
    }

    /// <summary>Reads the status and failure reason of each distinct COPY transfer queued for a request's series.</summary>
    /// <param name="requestPk">mvr.Request.RequestPk.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>One entry per COPY transfer.</returns>
    public async Task<List<StatusReason>> GetCopyStatesForRequestAsync(long requestPk, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<StatusReason>(Cmd(@"
SELECT t.Status, t.FailureReason
FROM mvr.Transfer t
WHERE t.TransferId IN (SELECT DISTINCT CopyTransferId FROM mvr.RequestSeries WHERE RequestPk = @requestPk AND CopyTransferId IS NOT NULL)",
            new { requestPk }, ct))).ToList();
    }

    // ---- Results & audit ---------------------------------------------------------------------

    /// <summary>Reads a job's requests for the results file.</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>One row per request, ordered by line number.</returns>
    public async Task<List<ResultRow>> GetResultRowsAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<ResultRow>(Cmd(@"
SELECT RequestId, LineNumber, ReferenceDate, WindowStart, WindowEnd, Status, MatchedStudyCount, SelectedSeriesCount, Message
FROM mvr.Request WHERE JobId = @jobId ORDER BY LineNumber", new { jobId }, ct))).ToList();
    }

    /// <summary>Reads every series considered for a job's requests, with the status of its COPY transfer, for the series manifest.</summary>
    /// <param name="jobId">mvr.Job.JobId.</param>
    /// <param name="ct">Cancels the database call.</param>
    /// <returns>Rows ordered by request line number, study date, study UID and series description.</returns>
    public async Task<List<ManifestRow>> GetManifestRowsAsync(long jobId, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        return (await cn.QueryAsync<ManifestRow>(Cmd(@"
SELECT r.RequestId, rs.StudyDate, rs.StudyInstanceUid, rs.SeriesInstanceUid, rs.Modality, rs.StudyDescription,
       rs.SeriesDescription, rs.Selected, rs.Reason, t.Status AS CopyStatus, t.MimJobId AS CopyMimJobId
FROM mvr.RequestSeries rs
JOIN mvr.Request r ON r.RequestPk = rs.RequestPk
LEFT JOIN mvr.Transfer t ON t.TransferId = rs.CopyTransferId
WHERE r.JobId = @jobId
ORDER BY r.LineNumber, rs.StudyDate, rs.StudyInstanceUid, rs.SeriesDescription", new { jobId }, ct))).ToList();
    }

    /// <summary>Appends a row to mvr.AuditEvent.</summary>
    /// <param name="jobId">Related job, or null.</param>
    /// <param name="transferId">Related transfer, or null.</param>
    /// <param name="eventType">Event code (VARCHAR(64)), for example JOB_COMPLETED or TRANSFER_REJECTED.</param>
    /// <param name="detail">Free text, truncated to 2000 characters; null for none.</param>
    /// <param name="ct">Cancels the database call.</param>
    public async Task AuditAsync(long? jobId, long? transferId, string eventType, string? detail, CancellationToken ct)
    {
        await using var cn = await OpenAsync(ct);
        await cn.ExecuteAsync(Cmd(@"
INSERT INTO mvr.AuditEvent (JobId, TransferId, EventType, Detail) VALUES (@jobId, @transferId, @eventType, @detail)",
            new { jobId, transferId, eventType, detail = MimAssistantClient.Truncate(detail, 2000) }, ct));
    }
}
