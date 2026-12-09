namespace MimVnaRetrieval;

/// <summary>
/// Service behaviour. Bound from the "Service" section of <c>appsettings.json</c> (environment variables such as
/// <c>Service__FilePollSeconds</c> override it) and checked at startup by <see cref="ServiceOptionsValidator"/>.
/// </summary>
public sealed class ServiceOptions
{
    // Folders (keep all of them on the same volume so File.Move is atomic).
    /// <summary>Folder where submitters drop job files; polled every <see cref="FilePollSeconds"/>. Default <c>D:\MimVnaRetrieval\Inbox</c> (same in appsettings.json).
    /// Must be set and differ from the other four data folders. Must already exist (the service never creates it).</summary>
    public string InboxPath { get; set; } = @"D:\MimVnaRetrieval\Inbox";
    /// <summary>Folder where an accepted job file is moved (renamed <c>yyyyMMdd-HHmmss_&lt;original name&gt;</c>) while it is ingested and its job runs.
    /// Default <c>D:\MimVnaRetrieval\Processing</c> (same in appsettings.json). Must be set and differ from the other four data folders. Must already exist.</summary>
    public string ProcessingPath { get; set; } = @"D:\MimVnaRetrieval\Processing";
    /// <summary>Folder for the result files (<c>.requests.csv</c> and <c>.series.csv</c>) of finished jobs, readable by the submitter group.
    /// Default <c>D:\MimVnaRetrieval\Completed</c> (same in appsettings.json). Must be set and differ from the other four data folders. Must already exist.</summary>
    public string CompletedPath { get; set; } = @"D:\MimVnaRetrieval\Completed";
    /// <summary>Folder for the <c>.errors.txt</c> report of each rejected job file (the original goes to <see cref="ArchivePath"/>).
    /// Default <c>D:\MimVnaRetrieval\Rejected</c> (same in appsettings.json). Must be set and differ from the other four data folders. Must already exist.</summary>
    public string RejectedPath { get; set; } = @"D:\MimVnaRetrieval\Rejected";
    /// <summary>
    /// Service-only folder for original job files after they are rejected or their results are written.
    /// Originals contain MRNs, so they must never sit in Completed/Rejected, which the submitter group can read.
    /// Default <c>D:\MimVnaRetrieval\Archive</c> (same in appsettings.json). Must be set and differ from the other four data folders. Must already exist.
    /// </summary>
    public string ArchivePath { get; set; } = @"D:\MimVnaRetrieval\Archive";
    /// <summary>Extension, including the leading dot, of the files the service picks up from the inbox and processing folders (matched as <c>*&lt;extension&gt;</c>).
    /// Default <c>.mimjob</c> (same in appsettings.json). Must be non-blank and start with '.'.</summary>
    public string JobFileExtension { get; set; } = ".mimjob";

    /// <summary>The five data folders the service uses: <see cref="InboxPath"/>, <see cref="ProcessingPath"/>, <see cref="CompletedPath"/>,
    /// <see cref="RejectedPath"/> and <see cref="ArchivePath"/>. install-service.ps1 creates and locks them down.</summary>
    public IEnumerable<string> DataFolders => new[] { InboxPath, ProcessingPath, CompletedPath, RejectedPath, ArchivePath };

    /// <summary>
    /// Data folders that do not exist. The service never creates them itself: a folder created at runtime inherits
    /// the volume's default ACL, which would expose PHI. Run deploy\install-service.ps1 to create them.
    /// The intake worker throws at startup (stopping the host) when this list is not empty.
    /// </summary>
    /// <returns>The configured data folder paths for which <c>Directory.Exists</c> is false; empty when all exist.</returns>
    public IReadOnlyList<string> MissingDataFolders() => DataFolders.Where(d => !Directory.Exists(d)).ToList();

    // Loop timing.
    /// <summary>Seconds between scans of the inbox and processing folders. Default 15 (same in appsettings.json). Validation: at least 1.</summary>
    public int FilePollSeconds { get; set; } = 15;
    /// <summary>Seconds an inbox file must stay unchanged (same size and last-write time, first seen unchanged at an earlier scan) before it is moved to processing,
    /// so half-copied files are not taken. Default 10 (same in appsettings.json). Validation: at least 0. In practice the wait is rounded up to the next scan,
    /// so it is never shorter than <see cref="FilePollSeconds"/>.</summary>
    public int FileStableSeconds { get; set; } = 10;
    /// <summary>Seconds between cycles of the engine that submits, polls and closes MIM transfers. Default 30 (same in appsettings.json). Validation: at least 1.</summary>
    public int EnginePollSeconds { get; set; } = 30;

    // Throttling (global, across all jobs).
    /// <summary>Global limit, across all jobs, on RETRIEVE transfers (VNA to staging list) active in MIM at once; also the ceiling for a job's own
    /// <c>--max-concurrent</c> directive (a larger value is lowered with a warning). Count. Default 1 (same in appsettings.json). Validation: at least 1.</summary>
    public int MaxConcurrentRetrievals { get; set; } = 1;
    /// <summary>Global limit, across all jobs, on COPY or MOVE transfers (staging list to destination) active in MIM at once. Count.
    /// Default 2 (same in appsettings.json). Validation: at least 1.</summary>
    public int MaxConcurrentCopies { get; set; } = 2;

    // Limits.
    /// <summary>Largest value, in days, a job file may give for <c>--window-days</c> (each request searches reference date plus or minus that many days);
    /// a larger value rejects the job. Default 90 (same in appsettings.json). Validation: 0 to 3650.</summary>
    public int MaxWindowDays { get; set; } = 90;
    /// <summary>Longest span, in days from first start to last end, that overlapping or adjacent windows of the same patient and modality may be merged into one
    /// VNA retrieval. Merging stops when the merged span would exceed it; a single window longer than this is still retrieved on its own, not rejected.
    /// Default 120 (same in appsettings.json). Validation: at least 1.</summary>
    public int MaxMergedWindowDays { get; set; } = 120;
    /// <summary>Largest number of request rows in one job file; a job with more rows is rejected. Count. Default 2000 (same in appsettings.json). Validation: at least 1.</summary>
    public int MaxRowsPerJob { get; set; } = 2000;

    /// <summary>
    /// Series per Clinical -> destination copy request. 1 = one exact SeriesInstanceUID per request; above 1 sends an OR
    /// group of UIDs. 5 was verified against MIM in pilot Test A (2026-12-07: every UID matched, none missing or duplicated).
    /// Count. Default 5 (same in appsettings.json). Validation: at least 1.
    /// </summary>
    public int MaxSeriesPerCopyRequest { get; set; } = 5;

    // Retry / reconciliation.
    /// <summary>Most times one transfer is submitted to MIM. Used when a submission's outcome is unknown and no MIM job is found (resubmit while attempts are
    /// fewer than this, else fail) and when a COPY finds no series in the staging list yet (retry while attempts are fewer than this, else fail).
    /// Count. Default 3 (same in appsettings.json). Validation: at least 1.</summary>
    public int MaxSubmitAttempts { get; set; } = 3;
    /// <summary>Minutes after a submission of unknown outcome before the service decides that MIM never received it (and resubmits or fails it);
    /// until then it keeps looking for the matching MIM job. Minutes. Default 10 (same in appsettings.json). Validation: at least 1.</summary>
    public int ReconcileGraceMinutes { get; set; } = 10;
    /// <summary>Minutes to wait before resubmitting a COPY or MOVE that MIM answered with "no series found" (the staging list may still be indexing
    /// series that just arrived). Minutes. Default 5 (same in appsettings.json). Validation: at least 1.</summary>
    public int CopyNoSeriesRetryMinutes { get; set; } = 5;
    /// <summary>Minutes after submission at which a RETRIEVE transfer that is still not finished in MIM is marked FAILED (stalled); the MIM job is not cancelled.
    /// Also the time after which an unknown-outcome RETRIEVE whose only candidate MIM jobs cannot be attributed is failed, and after which a
    /// SUBMITTED RETRIEVE whose MIM job history MIM no longer returns is failed.
    /// Minutes. Default 240 (same in appsettings.json). Validation: at least 1.</summary>
    public int RetrievalStallMinutes { get; set; } = 240;
    /// <summary>Minutes after submission at which a COPY or MOVE transfer that is still not finished in MIM is marked FAILED (stalled); the MIM job is not cancelled.
    /// Same additional uses as <see cref="RetrievalStallMinutes"/>. Minutes. Default 60 (same in appsettings.json). Validation: at least 1.</summary>
    public int CopyStallMinutes { get; set; } = 60;

    // Defaults used when a job file omits the directive.
    /// <summary>MIM search source used when a job file has no <c>--source</c> directive. Default <c>OSU_RAD</c> (same in appsettings.json).
    /// No validation of its own, but the resulting job is still checked against <see cref="AllowedSources"/>.</summary>
    public string DefaultSource { get; set; } = "OSU_RAD";
    /// <summary>MIM send-to destination (the staging AE) used when a job file has no <c>--staging-ae</c> directive. Default is a built-in MIM unique ID
    /// (same value in appsettings.json; not reproduced here). No validation of its own, but the resulting job is still checked against <see cref="AllowedStagingAes"/>.</summary>
    public string DefaultStagingAe { get; set; } = "c51764f2-03d9-44b1-bb29-dfc012d892bf";
    /// <summary>MIM search source (the staging list) used when a job file has no <c>--staging-list</c> directive. Default <c>Clinical</c> (same in appsettings.json).
    /// No validation of its own, but the resulting job is still checked against <see cref="AllowedStagingLists"/>.</summary>
    public string DefaultStagingList { get; set; } = "Clinical";

    // Allow-lists. Job files can only reference locations listed here (name or uniqueId).
    /// <summary>Names or unique IDs a job's <c>--source</c> may use (compared ignoring case). Code default: empty list; appsettings.json: <c>OSU_RAD</c>.
    /// Validation: at least one non-blank entry, otherwise the service refuses to start.</summary>
    public List<string> AllowedSources { get; set; } = new();
    /// <summary>Names or unique IDs a job's <c>--staging-ae</c> may use (compared ignoring case). Code default: empty list; appsettings.json: the default staging AE ID.
    /// Validation: at least one non-blank entry, otherwise the service refuses to start.</summary>
    public List<string> AllowedStagingAes { get; set; } = new();
    /// <summary>Names or unique IDs a job's <c>--staging-list</c> may use (compared ignoring case). Code default: empty list; appsettings.json: <c>Clinical</c>.
    /// Validation: at least one non-blank entry, otherwise the service refuses to start.</summary>
    public List<string> AllowedStagingLists { get; set; } = new();
    /// <summary>Names or unique IDs a job's <c>--destination</c> may use (compared ignoring case). Code default: empty list; appsettings.json: <c>Research</c>,
    /// <c>Research Data</c>, <c>Temp Patient List</c>. Validation: at least one non-blank entry, otherwise the service refuses to start.</summary>
    public List<string> AllowedDestinations { get; set; } = new();

    /// <summary>When true a job may use <c>--final-op=MOVE</c>, which deletes the series from the staging list after copying. Off by default
    /// (code default false; appsettings.json false). Even when true, MOVE from a list named in <see cref="ClinicalStagingLists"/> is refused. No validation.</summary>
    public bool AllowMoveFromStaging { get; set; } = false;

    /// <summary>
    /// Staging lists that also serve clinical care. MOVE from these is always refused, even if
    /// <see cref="AllowMoveFromStaging"/> is true, because it could delete series that existed before retrieval.
    /// Names compared ignoring case. Code default: a list holding <c>Clinical</c>; appsettings.json: <c>Clinical</c>. No validation.
    /// </summary>
    public List<string> ClinicalStagingLists { get; set; } = new() { "Clinical" };
}

/// <summary>MIM Assistant web API connection. Bound from the "MimApi" section of <c>appsettings.json</c> (environment variables such as
/// <c>MimApi__BaseUrl</c> override it) and checked at startup by <see cref="MimApiOptionsValidator"/>.</summary>
public sealed class MimApiOptions
{
    /// <summary>Base address of the MIM Assistant API. Code default and appsettings.json: <c>https://&lt;mim-server&gt;:17443/mim/api/v1/assistant/</c>
    /// (a site-specific host that must be checked on every deployment; the actual host name is not reproduced here). The host is the fully qualified
    /// name, because MIM's generated certificate lists that name and not the short one. A trailing '/' is added when missing.
    /// Validation: an absolute URL with the https scheme.</summary>
    public string BaseUrl { get; set; } = "https://mim-server.example.org:17443/mim/api/v1/assistant/";
    /// <summary>Path of the DPAPI-protected bearer token file written by <c>protect-token</c> and read by the service.
    /// Default <c>D:\MimVnaRetrieval\Secrets\mim-assistant-token.bin</c> (same in appsettings.json). Validation: must be non-blank.
    /// The folder must already exist when the token is saved.</summary>
    public string TokenFile { get; set; } = @"D:\MimVnaRetrieval\Secrets\mim-assistant-token.bin";

    /// <summary>Sent as the Request-Timeout header. MIM interprets this value in SECONDS. Default 180 (same in appsettings.json). Validation: at least 1.</summary>
    public int RequestTimeoutSeconds { get; set; } = 180;

    /// <summary>Client-side HTTP timeout in seconds; must exceed <see cref="RequestTimeoutSeconds"/>. Default 240 (same in appsettings.json).
    /// Validation: strictly greater than RequestTimeoutSeconds. The service also waits this long plus 30 seconds for an in-flight transfer request when stopping.</summary>
    public int HttpTimeoutSeconds { get; set; } = 240;

    /// <summary>
    /// Optional thumbprint of the MIM server certificate. Used only when normal Windows
    /// chain validation fails (self-signed / internal CA not trusted). Never a blanket bypass.
    /// Accepts SHA-256 (64 hex digits, preferred) or SHA-1 (40 hex digits), with optional spaces or colons.
    /// Code default: null (none); appsettings.json: empty string (none). Validation: when not blank it must be 64 or 40 hex digits.
    /// </summary>
    public string? TrustedCertificateThumbprint { get; set; }

    /// <summary>Minutes MIM search sources and send-to destinations are cached before being reloaded; 0 reloads on every use. Minutes.
    /// Default 30 (same in appsettings.json). Validation: at least 0.</summary>
    public int LocationCacheMinutes { get; set; } = 30;
}
