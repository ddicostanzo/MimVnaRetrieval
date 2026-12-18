using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval;

// ---------------------------------------------------------------------------------------------
// Models (MIM Assistant API 7.4, assistant.yaml)
// ---------------------------------------------------------------------------------------------

/// <summary>
/// A MIM Assistant data location (the DataLocationIdentifier schema in assistant.yaml), as returned by GET /search-sources and
/// GET /send-to-destinations and as embedded in POST /transfer bodies. Which properties are filled depends on <see cref="Type"/>;
/// the rest stay null. Stored as JSON on mvr.Job (SourceLocationJson, StagingLocationJson, StagingListJson, DestinationJson).
/// </summary>
public sealed class DataLocation
{
    /// <summary>uniqueId: GUID text that identifies the location in MIM; the key used when a job names a location by GUID.</summary>
    public string? UniqueId { get; set; }
    /// <summary>type: DCM (DICOM node), RPL (MIMpacs patient list), FOLDER, CLOUD or GROUP. This service resolves only DCM and RPL locations.</summary>
    public string? Type { get; set; }
    /// <summary>description: user-friendly text (FOLDER locations).</summary>
    public string? Description { get; set; }
    /// <summary>path: on-disk folder of a FOLDER location.</summary>
    public string? Path { get; set; }
    /// <summary>serverId: GUID of the MIMpacs server that hosts an RPL patient list.</summary>
    public string? ServerId { get; set; }
    /// <summary>patientListName: user-visible patient list name (RPL). The match key when a job names a patient list.</summary>
    public string? PatientListName { get; set; }
    /// <summary>networkAddress: host name of the DCM or RPL server.</summary>
    public string? NetworkAddress { get; set; }
    /// <summary>port: TCP port of the DCM or RPL server.</summary>
    public int? Port { get; set; }
    /// <summary>aeTitle: DICOM Application Entity title (DCM). The match key when a job names a DICOM node.</summary>
    public string? AeTitle { get; set; }
    /// <summary>MIMcloud account name (CLOUD). Not in the DataLocationIdentifier schema of assistant.yaml; used only by <see cref="DisplayName"/>.</summary>
    public string? AccountName { get; set; }
    /// <summary>MIMcloud account type (CLOUD). Not in the DataLocationIdentifier schema of assistant.yaml; carried through unchanged.</summary>
    public string? AccountType { get; set; }

    /// <summary>
    /// Label for logs and messages, chosen by <see cref="Type"/>: DCM gives AE title with address and port, RPL the patient list
    /// name, FOLDER the description or path, CLOUD the account name, anything else the uniqueId. Never null; empty when the field
    /// is missing. Not serialized.
    /// </summary>
    [JsonIgnore]
    public string DisplayName => Type switch
    {
        "DCM" => $"{AeTitle} ({NetworkAddress}:{Port})",
        "RPL" => PatientListName ?? "",
        "FOLDER" => Description ?? Path ?? "",
        "CLOUD" => AccountName ?? "",
        _ => UniqueId ?? ""
    };

    /// <summary>Shallow copy. Safe because every member is a value or an immutable string; lets callers alter a copy without touching the cached location list.</summary>
    public DataLocation Clone() => (DataLocation)MemberwiseClone();
}

/// <summary>
/// A single series filter: a DICOM tag, an operator and a value (SeriesFilter in assistant.yaml). Serialized with an "@type"
/// discriminator so MIM can deserialize it.
/// </summary>
public sealed class SeriesFilter
{
    /// <summary>Serialized as "@type" (always "SeriesFilter"), written first. Read-only.</summary>
    [JsonPropertyName("@type"), JsonPropertyOrder(-10)]
    public string TypeName => "SeriesFilter";
    /// <summary>tag: DICOM tag name to compare, for example PatientId, Modality, StudyDate or SeriesInstanceUID.</summary>
    public string Tag { get; init; } = "";
    /// <summary>operator: comparison from the spec enum, for example IS or IS_GREATER_THAN_OR_EQUAL_TO. Defaults to IS.</summary>
    public string Operator { get; init; } = "IS";
    /// <summary>value: text to compare with the tag. The format depends on the tag (dates are yyyyMMdd here). Omitted from the JSON when null.</summary>
    public string? Value { get; init; }
}

/// <summary>
/// Filters combined by one logical <see cref="Condition"/> (SeriesFilterGroup in assistant.yaml). Groups may nest.
/// Serialized with an "@type" discriminator.
/// </summary>
public sealed class SeriesFilterGroup
{
    /// <summary>Serialized as "@type" (always "SeriesFilterGroup"), written first. Read-only.</summary>
    [JsonPropertyName("@type"), JsonPropertyOrder(-10)]
    public string TypeName => "SeriesFilterGroup";
    /// <summary>condition: AND, OR or NOT, applied across <see cref="Filters"/>. Defaults to AND.</summary>
    public string Condition { get; init; } = "AND";
    /// <summary>SeriesFilter or SeriesFilterGroup instances (serialized by runtime type).</summary>
    public List<object> Filters { get; init; } = new();
}

/// <summary>Which series to process and where to find them (SeriesSearchParam in assistant.yaml); the seriesToMove part of a transfer.</summary>
public sealed class SeriesSearchParam
{
    /// <summary>seriesFilter: the root filter group that selects the series.</summary>
    public SeriesFilterGroup SeriesFilter { get; init; } = new();
    /// <summary>dataLocationIdentifier: the location searched. For a retrieval it is the VNA DICOM node; for a copy it is the staging patient list.</summary>
    public DataLocation DataLocationIdentifier { get; init; } = new();
}

/// <summary>
/// Body of POST /transfer: copy or move the series found by <see cref="SeriesToMove"/> to <see cref="Destination"/>.
/// Serialized with <see cref="MimJson.Options"/> and stored verbatim in mvr.Transfer.PayloadJson, so a retry resends the same bytes.
/// </summary>
public sealed class TransferRequest
{
    /// <summary>seriesToMove: the series to process and the location to search for them.</summary>
    public SeriesSearchParam SeriesToMove { get; init; } = new();
    /// <summary>destination: where the series go. A retrieval targets the MIM DICOM receiver; a copy targets the destination patient list.</summary>
    public DataLocation Destination { get; init; } = new();
    /// <summary>type: COPY or MOVE. MOVE deletes the series from the source after a successful copy (MIM does the delete). Defaults to COPY.</summary>
    public string Type { get; init; } = "COPY";
}

/// <summary>Response of POST /transfer (MessageFeedback in assistant.yaml). Only the fields this service reads are modelled.</summary>
public sealed class MessageFeedback
{
    /// <summary>acknowledged: true when MIM Assistant received the message and attempted to start the job.</summary>
    public bool Acknowledged { get; set; }
    /// <summary>jobIds: IDs of the MIM jobs created, to be tracked through GET /job-history/{job-id}. Null or empty when none were created.</summary>
    public List<string>? JobIds { get; set; }
}

/// <summary>Error body returned by MIM on HTTP failures (WebApiErrorMessage in assistant.yaml).</summary>
public sealed class WebApiError
{
    /// <summary>userFriendlyMessage: text meant for people. Not logged or stored, because MIM may echo filter values in it.</summary>
    public string? UserFriendlyMessage { get; set; }
    /// <summary>machineParsableError: stable error code, for example NO_SERIES or FORWARD_TIME_OUT. Drives error classification in <see cref="MimAssistantClient.TransferAsync"/>.</summary>
    public string? MachineParsableError { get; set; }
}

/// <summary>State of one MIM Assistant job (JobHistory in assistant.yaml), from GET /job-history/{job-id} and GET /recent-activity/{status}. Only the fields this service uses are modelled.</summary>
public sealed class MimJobHistory
{
    /// <summary>jobId: the MIM job GUID text; matches mvr.Transfer.MimJobId.</summary>
    public string? JobId { get; set; }
    /// <summary>ruleId: GUID of the rule that produced the job; null or empty for jobs created through POST /transfer.</summary>
    public string? RuleId { get; set; }
    /// <summary>ruleName: name of that rule.</summary>
    public string? RuleName { get; set; }
    /// <summary>status: MIM job status (JobStatus in assistant.yaml), for example WAITING, RUNNING, FINISHED, FAILED, UNKNOWN, CANCELLED, REJECTED or CANT_RETRY. Not the same vocabulary as <see cref="TransferStatus"/>.</summary>
    public string? Status { get; set; }
    /// <summary>patientId: the patient ID of the job. May be omitted or a placeholder text when a job covers several patients.</summary>
    public string? PatientId { get; set; }
    /// <summary>failureReason: MIM text describing why the job failed.</summary>
    public string? FailureReason { get; set; }
    /// <summary>receivedTime: when MIM received the job, as text in the MIM timestamp form (see <see cref="MimTime"/>).</summary>
    public string? ReceivedTime { get; set; }
    /// <summary>processedTime: when MIM began processing, as MIM timestamp text.</summary>
    public string? ProcessedTime { get; set; }
    /// <summary>completedTime: when the job ended, as MIM timestamp text.</summary>
    public string? CompletedTime { get; set; }
    /// <summary>lastModified: when the job last changed, as MIM timestamp text; compared with the updated-since query of recent-activity.</summary>
    public string? LastModified { get; set; }
    /// <summary>series: the series the job covered, one dictionary per series keyed by DICOM field name (StudyInstanceUID, SeriesInstanceUID, Modality, ...). Read with <see cref="SeriesFields.Get"/>.</summary>
    public List<Dictionary<string, JsonElement>>? Series { get; set; }
    /// <summary>previousAttempts: retry lineage. A retry cannot be attributed to a new submission.</summary>
    public List<string>? PreviousAttempts { get; set; }
    /// <summary>sourceIdentifier: the location the job read from.</summary>
    public DataLocation? SourceIdentifier { get; set; }
    /// <summary>destinationIdentifier: the location the job wrote to.</summary>
    public DataLocation? DestinationIdentifier { get; set; }
}

/// <summary>Response of GET /recent-activity/{status} (RecentActivity in assistant.yaml); only the job list is modelled.</summary>
public sealed class RecentActivity
{
    /// <summary>jobs: the job histories updated in the requested window. Null when MIM sends none.</summary>
    public List<MimJobHistory>? Jobs { get; set; }
}

/// <summary>How a transfer POST to the MIM Assistant API ended, as classified by the client.</summary>
public enum TransferOutcome
{
    /// <summary>MIM acknowledged the request and returned usable job IDs.</summary>
    Accepted,
    /// <summary>MIM found no series matching the filter (MIM error code NO_SERIES).</summary>
    NoSeries,
    /// <summary>MIM may or may not have created a job (timeout, network error, 5xx, unusable response); reconcile, never resend blindly.</summary>
    Uncertain,
    /// <summary>MIM refused the request (client error); retrying the same payload will not help.</summary>
    Rejected,
    /// <summary>
    /// MIM certainly did not process the request (token unavailable, 401/403, or 429 throttling without a MIM error code). The transfer
    /// is put back unchanged and submissions pause; it is not the transfer's fault.
    /// </summary>
    NotSent
}

/// <summary>
/// Classified result of one POST /transfer attempt, produced by <see cref="MimAssistantClient.TransferAsync"/>. The outcome tells the
/// caller whether MIM may have created a job, which decides between retry, reconcile and fail.
/// </summary>
/// <param name="Outcome">How the attempt ended: see <see cref="TransferOutcome"/>.</param>
/// <param name="JobIds">MIM job IDs created; non-empty only when <paramref name="Outcome"/> is Accepted, otherwise empty.</param>
/// <param name="ErrorCode">MIM machine-parsable error, a client-side code such as CLIENT_TIMEOUT, HTTP_ERROR, HTTP_429, UNEXPECTED_RESPONSE or UNEXPECTED_JOB_ID, or "HTTP_" plus the status; null when accepted.</param>
/// <param name="Message">Human-readable detail (MIM message or a short client message); null when accepted.</param>
public sealed record TransferResult(TransferOutcome Outcome, IReadOnlyList<string> JobIds, string? ErrorCode, string? Message);

/// <summary>
/// A MIM API call that failed: a non-success HTTP status, an unreadable body, or an unavailable bearer token (status 0,
/// code <see cref="MimAssistantClient.TokenUnavailable"/>).
/// </summary>
public sealed class MimApiException : Exception
{
    /// <summary>HTTP status code of the failed response, or 0 when no request was made (token problem).</summary>
    public int StatusCode { get; }
    /// <summary>MIM machineParsableError, or a client code (TOKEN_UNAVAILABLE, BAD_JSON, EMPTY); null when MIM sent none.</summary>
    public string? Code { get; }
    /// <summary>Creates the exception; the message is "MIM API returned {status} {code}: {message}".</summary>
    /// <param name="statusCode">HTTP status code, or 0 when no request was sent.</param>
    /// <param name="code">Machine-parsable error code; may be null.</param>
    /// <param name="message">Detail text. Never contains response body text, only its length.</param>
    public MimApiException(int statusCode, string? code, string message)
        : base($"MIM API returned {statusCode} {code}: {message}")
    {
        StatusCode = statusCode;
        Code = code;
    }
}

/// <summary>JSON settings shared by every MIM request and response.</summary>
public static class MimJson
{
    /// <summary>camelCase, nulls omitted. SerializeToUtf8Bytes never writes a BOM.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>Conversion between DateTimeOffset values and the timestamp text MIM uses.</summary>
public static class MimTime
{
    /// <summary>Formats as 2026-12-03T11:18:00.000-0500 (the form MIM accepted in testing).</summary>
    /// <param name="t">The instant to format; its own offset is kept.</param>
    /// <returns>Text like 2026-12-03T11:18:00.000-0500: millisecond precision and a +hhmm / -hhmm offset without a colon.</returns>
    public static string Format(DateTimeOffset t)
    {
        var sign = t.Offset < TimeSpan.Zero ? "-" : "+";
        return t.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture)
               + sign + t.Offset.Duration().ToString("hhmm", CultureInfo.InvariantCulture);
    }

    /// <summary>Parses MIM timestamp text, accepting the +hhmm form (no colon) as well as +hh:mm.</summary>
    /// <param name="s">Text to parse; null, empty or whitespace gives false.</param>
    /// <param name="value">The parsed instant, or default when parsing fails.</param>
    /// <returns>True when the text was parsed.</returns>
    public static bool TryParse(string? s, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var x = s.Trim();
        if (x.Length > 5 && (x[^5] == '+' || x[^5] == '-') && x[^4..].All(char.IsDigit))
            x = x[..^2] + ":" + x[^2..];
        return DateTimeOffset.TryParse(x, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    /// <summary>Calendar date as written by MIM (no time-zone conversion).</summary>
    /// <param name="s">MIM timestamp text; only the first 10 characters (yyyy-MM-dd) are read.</param>
    /// <returns>The calendar date, or null when the text is null, shorter than 10 characters or not yyyy-MM-dd.</returns>
    public static DateTime? DatePart(string? s)
    {
        if (s is { Length: >= 10 } &&
            DateTime.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        return null;
    }
}

/// <summary>Builds the series filters and request JSON for the two kinds of POST /transfer this service sends.</summary>
public static class FilterBuilder
{
    private static SeriesFilter F(string tag, string op, string value) => new() { Tag = tag, Operator = op, Value = value };

    /// <summary>Step 1: Patient ID + modality + inclusive Study Date range (verified against OSU_RAD).</summary>
    /// <param name="mrn">The patient's MRN, matched against the PatientId tag.</param>
    /// <param name="modality">DICOM modality code matched against the Modality tag.</param>
    /// <param name="start">First study date of the window (inclusive); sent as yyyyMMdd.</param>
    /// <param name="end">Last study date of the window (inclusive); sent as yyyyMMdd.</param>
    /// <returns>An AND group of PatientId, Modality and the two StudyDate bounds.</returns>
    public static SeriesFilterGroup Retrieval(string mrn, string modality, DateTime start, DateTime end) => new()
    {
        Condition = "AND",
        Filters = new List<object>
        {
            F("PatientId", "IS", mrn),
            F("Modality", "IS", modality),
            F("StudyDate", "IS_GREATER_THAN_OR_EQUAL_TO", start.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
            F("StudyDate", "IS_LESS_THAN_OR_EQUAL_TO", end.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
        }
    };

    /// <summary>Step 2: exact SeriesInstanceUID(s). One UID uses AND (verified); several use OR (not yet verified).</summary>
    /// <param name="uids">SeriesInstanceUIDs to match; callers pass at least one.</param>
    /// <returns>A group with one SeriesInstanceUID filter per UID: AND for a single UID, OR for several.</returns>
    public static SeriesFilterGroup SeriesUids(IReadOnlyList<string> uids) => new()
    {
        Condition = uids.Count == 1 ? "AND" : "OR",
        Filters = uids.Select(u => (object)F("SeriesInstanceUID", "IS", u)).ToList()
    };

    /// <summary>Serializes a transfer request with <see cref="MimJson.Options"/>; the result is stored as mvr.Transfer.PayloadJson and sent as is.</summary>
    /// <param name="request">The request to serialize.</param>
    /// <returns>The JSON text (camelCase, nulls omitted).</returns>
    public static string ToJson(TransferRequest request) => JsonSerializer.Serialize(request, MimJson.Options);
}

/// <summary>Reads fields from the per-series dictionaries in <see cref="MimJobHistory.Series"/>.</summary>
public static class SeriesFields
{
    /// <summary>Looks up a field by name, ignoring case (MIM mixes StudyInstanceUID and similar casings).</summary>
    /// <param name="d">The series dictionary.</param>
    /// <param name="key">The field name, for example SeriesInstanceUID.</param>
    /// <returns>The value as text (non-string JSON values are rendered with ToString), or null when the key is absent.</returns>
    public static string? Get(Dictionary<string, JsonElement> d, string key)
    {
        foreach (var kv in d)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                return kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() : kv.Value.ToString();
        }
        return null;
    }
}

// ---------------------------------------------------------------------------------------------
// Client
// ---------------------------------------------------------------------------------------------

/// <summary>
/// Client for the MIM Assistant web API (assistant.yaml). Adds the bearer token to each request. GET calls throw
/// <see cref="MimApiException"/> on failure; <see cref="TransferAsync"/> instead classifies the outcome, because a failed POST may or may not have created a job.
/// </summary>
public sealed class MimAssistantClient
{
    /// <summary>Name of the HttpClient registered for MIM; carries the base address and timeout.</summary>
    public const string HttpClientName = "mim-assistant";
    /// <summary>Error code used when the bearer token file cannot be read; nothing was sent to MIM.</summary>
    public const string TokenUnavailable = "TOKEN_UNAVAILABLE";
    /// <summary>Longest MIM job ID the service accepts; matches the VARCHAR(64) of mvr.Transfer.MimJobId.</summary>
    public const int MaxJobIdLength = 64;

    /// <summary>Identifies the endpoint and receipt window qualified for exclusive recovery without storing a URL.</summary>
    internal string RecoveryKey => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes($"{_opt.BaseUrl.TrimEnd('/')}/{_opt.HttpTimeoutSeconds}")));

    /// <summary>Maximum elapsed time from the claim to receipt for a candidate history job.</summary>
    internal TimeSpan ReceiptWindow => TimeSpan.FromSeconds(_opt.HttpTimeoutSeconds);

    private readonly IHttpClientFactory _factory;
    private readonly TokenProvider _token;
    private readonly MimApiOptions _opt;
    private readonly ILogger<MimAssistantClient> _log;

    /// <summary>Creates the client.</summary>
    /// <param name="factory">Source of the named HttpClient (<see cref="HttpClientName"/>).</param>
    /// <param name="token">Supplies the bearer token.</param>
    /// <param name="opt">MIM API settings; RequestTimeoutSeconds is sent as the Request-Timeout header.</param>
    /// <param name="log">Logger.</param>
    public MimAssistantClient(IHttpClientFactory factory, TokenProvider token, IOptions<MimApiOptions> opt, ILogger<MimAssistantClient> log)
    {
        _factory = factory;
        _token = token;
        _opt = opt.Value;
        _log = log;
    }

    /// <summary>
    /// Builds an authenticated request. A missing or unreadable token file surfaces as
    /// <see cref="MimApiException"/> with code TOKEN_UNAVAILABLE, so callers can treat it like any other
    /// retryable API failure instead of crashing the cycle.
    /// </summary>
    private HttpRequestMessage Create(HttpMethod method, string relative)
    {
        string token;
        try { token = _token.Get(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or System.Security.Cryptography.CryptographicException)
        {
            throw new MimApiException(0, TokenUnavailable, ex.Message);
        }
        var req = new HttpRequestMessage(method, relative);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    private async Task<T> GetAsync<T>(string relative, CancellationToken ct)
    {
        using var req = Create(HttpMethod.Get, relative);
        using var resp = await _factory.CreateClient(HttpClientName).SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            // No body text, not even userFriendlyMessage: MIM may echo filter values, and this message is logged.
            throw new MimApiException((int)resp.StatusCode, TryError(body)?.MachineParsableError, BodySummary(body));
        if (string.IsNullOrWhiteSpace(body))
            throw new MimApiException((int)resp.StatusCode, "EMPTY", "Empty response body.");
        T? value;
        try { value = JsonSerializer.Deserialize<T>(body, MimJson.Options); }
        catch (JsonException ex)
        {
            // e.g. a proxy or login page returned with 200, or a schema change.
            throw new MimApiException((int)resp.StatusCode, "BAD_JSON", $"{ex.Message} {BodySummary(body)}");
        }
        return value ?? throw new MimApiException((int)resp.StatusCode, "EMPTY", "Empty response body.");
    }

    /// <summary>GET /search-sources: the locations MIM can query.</summary>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>All search sources (DICOM nodes, patient lists, folders, ...).</returns>
    /// <exception cref="MimApiException">The call failed or the response was not valid JSON.</exception>
    public Task<List<DataLocation>> GetSearchSourcesAsync(CancellationToken ct) =>
        GetAsync<List<DataLocation>>("search-sources", ct);

    /// <summary>GET /send-to-destinations: the locations MIM can send data to.</summary>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>All send-to destinations.</returns>
    /// <exception cref="MimApiException">The call failed or the response was not valid JSON.</exception>
    public Task<List<DataLocation>> GetSendToDestinationsAsync(CancellationToken ct) =>
        GetAsync<List<DataLocation>>("send-to-destinations", ct);

    /// <summary>GET /job-history/{job-id}.</summary>
    /// <param name="jobId">The MIM job ID; escaped for the URL.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The job history, or null when MIM answers 404 (the job is unknown to MIM).</returns>
    /// <exception cref="MimApiException">Any failure other than 404.</exception>
    public async Task<MimJobHistory?> GetJobHistoryAsync(string jobId, CancellationToken ct)
    {
        try { return await GetAsync<MimJobHistory>($"job-history/{Uri.EscapeDataString(jobId)}", ct); }
        catch (MimApiException ex) when (ex.StatusCode == 404) { return null; }
    }

    /// <summary>GET /recent-activity/{status}?updated-since=...: jobs with the given MIM status that changed since a time.</summary>
    /// <param name="status">MIM JobStatus value, put in the URL path as given (not escaped; callers pass fixed names such as FINISHED).</param>
    /// <param name="since">Lower bound for the job's last update; sent in MIM timestamp form.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The matching jobs. A missing list makes the scan incomplete.</returns>
    /// <exception cref="MimApiException">The call failed or the response was not valid JSON.</exception>
    public async Task<List<MimJobHistory>> GetRecentActivityAsync(string status, DateTimeOffset since, CancellationToken ct)
    {
        var s = Uri.EscapeDataString(MimTime.Format(since));
        var ra = await GetAsync<RecentActivity>($"recent-activity/{status}?updated-since={s}", ct);
        if (ra.Jobs is null || ra.Jobs.Any(h => h is null || string.IsNullOrWhiteSpace(h.JobId) ||
            !string.Equals(h.Status, status, StringComparison.OrdinalIgnoreCase)))
            throw new MimApiException(200, "INCOMPLETE_ACTIVITY", "Missing job list, ID or inconsistent status.");
        return ra.Jobs;
    }

    /// <summary>
    /// POST /transfer with the exact stored payload. Never throws for HTTP/network problems:
    /// anything where MIM may or may not have created a job is reported as Uncertain.
    /// </summary>
    /// <param name="payloadJson">The exact stored request body (<see cref="TransferRequest"/> JSON); sent unchanged as UTF-8 without a BOM.</param>
    /// <param name="ct">Cancels the wait for the response; when it fires the call throws OperationCanceledException rather than returning Uncertain.</param>
    /// <returns>
    /// NotSent when no request left or MIM refused before processing (token unavailable, 401/403, or 429 when MIM sends no error code); Accepted with the job IDs on a
    /// 200 with acknowledged and valid IDs; NoSeries for HTTP 400 with NO_SERIES; Rejected for other client errors; Uncertain for client timeout,
    /// network error, an unusable 200 body, FORWARD_TIME_OUT, 408 and 5xx.
    /// </returns>
    /// <exception cref="System.OperationCanceledException">The caller's token was cancelled (a client-side HTTP timeout is reported as Uncertain instead).</exception>
    public async Task<TransferResult> TransferAsync(string payloadJson, CancellationToken ct)
    {
        HttpRequestMessage req;
        try
        {
            req = Create(HttpMethod.Post, "transfer");
        }
        catch (MimApiException ex) when (ex.Code == TokenUnavailable)
        {
            // Token missing/unreadable: nothing was sent.
            return new(TransferOutcome.NotSent, Array.Empty<string>(), TokenUnavailable, ex.Message);
        }
        using var _ = req;
        req.Headers.TryAddWithoutValidation("Request-Timeout", _opt.RequestTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        req.Content = new ByteArrayContent(new System.Text.UTF8Encoding(false).GetBytes(payloadJson));
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await _factory.CreateClient(HttpClientName).SendAsync(req, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(TransferOutcome.Uncertain, Array.Empty<string>(), "CLIENT_TIMEOUT", "No response within the HTTP timeout.");
        }
        catch (HttpRequestException ex)
        {
            return new(TransferOutcome.Uncertain, Array.Empty<string>(), "HTTP_ERROR", ex.Message);
        }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode)
            {
                MessageFeedback? fb = null;
                try { fb = JsonSerializer.Deserialize<MessageFeedback>(text, MimJson.Options); } catch (JsonException) { }
                if (fb is { Acknowledged: true, JobIds.Count: > 0 })
                {
                    // Job IDs are stored in VARCHAR(64) and comma-joined; anything else cannot be tracked safely.
                    if (fb.JobIds!.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > MaxJobIdLength || id.Contains(',') || id.Trim() != id)
                        || fb.JobIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fb.JobIds.Count)
                        return new(TransferOutcome.Uncertain, Array.Empty<string>(), "UNEXPECTED_JOB_ID", BodySummary(text));
                    return new(TransferOutcome.Accepted, fb.JobIds!, null, null);
                }
                return new(TransferOutcome.Uncertain, Array.Empty<string>(), "UNEXPECTED_RESPONSE", BodySummary(text));
            }

            var code = TryError(text)?.MachineParsableError;
            // No body text, not even userFriendlyMessage: Message is logged and stored, and MIM may echo filter values.
            var msg = BodySummary(text);
            _log.LogInformation("POST /transfer returned {Status} {Code}", (int)resp.StatusCode, code);

            if (resp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                return new(TransferOutcome.NotSent, Array.Empty<string>(), "HTTP_" + (int)resp.StatusCode,
                    "MIM rejected the bearer token (expired, revoked, or missing the 'assistant' capability).");

            if (code is null)
            {
                // 429: the request was refused before processing; put it back and back off.
                if (resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                    return new(TransferOutcome.NotSent, Array.Empty<string>(), "HTTP_429", "MIM is throttling requests.");
            }

            return code switch
            {
                // A contradictory body must never turn an ambiguous transport failure into permission to retry.
                _ when (int)resp.StatusCode >= 500 || resp.StatusCode == System.Net.HttpStatusCode.RequestTimeout =>
                    new(TransferOutcome.Uncertain, Array.Empty<string>(), "HTTP_" + (int)resp.StatusCode, msg),
                "NO_SERIES" when resp.StatusCode == System.Net.HttpStatusCode.BadRequest =>
                    new(TransferOutcome.NoSeries, Array.Empty<string>(), code, msg),
                "NO_SERIES" or "FORWARD_TIME_OUT" => new(TransferOutcome.Uncertain, Array.Empty<string>(), code, msg),
                _ => new(TransferOutcome.Rejected, Array.Empty<string>(), code ?? "HTTP_" + (int)resp.StatusCode, msg)
            };
        }
    }

    private static WebApiError? TryError(string body)
    {
        try { return JsonSerializer.Deserialize<WebApiError>(body, MimJson.Options); }
        catch (JsonException) { return null; }
    }

    /// <summary>Describes a MIM response body by its length only, so its content never reaches a log or a stored message.</summary>
    private static string BodySummary(string body) => $"Response body: {body.Length} chars.";

    /// <summary>Shortens text to a maximum length, used before storing values in length-limited columns.</summary>
    /// <param name="s">Text to shorten; null gives an empty string.</param>
    /// <param name="max">Maximum length in characters.</param>
    /// <returns>The text, cut to <paramref name="max"/> characters when longer; never null.</returns>
    public static string Truncate(string? s, int max) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max]);
}

// ---------------------------------------------------------------------------------------------
// Location resolution
// ---------------------------------------------------------------------------------------------

/// <summary>The four locations a job needs, resolved by <see cref="LocationResolver.ResolveAsync"/>, plus the reasons any could not be resolved.</summary>
public sealed class ResolvedLocations
{
    /// <summary>DCM location from /search-sources: the VNA that retrievals read from. Null if unresolved.</summary>
    public DataLocation? Source { get; set; }          // DCM, from /search-sources (the VNA)
    /// <summary>DCM location from /send-to-destinations: the MIM DICOM receiver that retrievals send to. Null if unresolved.</summary>
    public DataLocation? Staging { get; set; }         // DCM, from /send-to-destinations (MIM receiver)
    /// <summary>RPL location from /search-sources: the patient list where the receiver files the retrieved data and copies read from. Null if unresolved.</summary>
    public DataLocation? StagingList { get; set; }     // RPL, from /search-sources (where the receiver files data)
    /// <summary>RPL location from /send-to-destinations: the patient list that copies write to. Null if unresolved.</summary>
    public DataLocation? Destination { get; set; }     // RPL, from /send-to-destinations
    /// <summary>One message per location that was missing or ambiguous; empty when all four resolved.</summary>
    public List<string> Errors { get; } = new();

    /// <summary>
    /// Copy destination without uniqueId. In testing, an RPL destination that carried a uniqueId on the
    /// same MIMpacs server was recorded oddly in job history; serverId + patientListName copied correctly.
    /// </summary>
    public DataLocation? CopyDestination
    {
        get
        {
            if (Destination is null) return null;
            var d = Destination.Clone();
            d.UniqueId = null;
            return d;
        }
    }
}

/// <summary>Finds a job's source, staging and destination locations in MIM's lists, with a timed cache of the lists.</summary>
public sealed class LocationResolver
{
    private readonly MimAssistantClient _mim;
    private readonly MimApiOptions _opt;
    private List<DataLocation>? _sources, _destinations;
    private DateTimeOffset _loadedAt;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Creates the resolver.</summary>
    /// <param name="mim">Client used to load the location lists.</param>
    /// <param name="opt">MIM API settings; LocationCacheMinutes sets the cache lifetime.</param>
    public LocationResolver(MimAssistantClient mim, IOptions<MimApiOptions> opt)
    {
        _mim = mim;
        _opt = opt.Value;
    }

    /// <summary>
    /// Returns the search sources and send-to destinations, reloading both from MIM when asked or when older than
    /// LocationCacheMinutes (0 means always reload). Calls are serialized by a lock.
    /// </summary>
    /// <param name="ct">Cancels the lock wait and the MIM calls.</param>
    /// <param name="refresh">True to bypass the cache.</param>
    /// <returns>The cached or freshly loaded lists.</returns>
    /// <exception cref="MimApiException">MIM could not be reached; the previous cache is kept.</exception>
    public async Task<(List<DataLocation> Sources, List<DataLocation> Destinations)> GetAllAsync(CancellationToken ct, bool refresh = false)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (refresh || _sources is null || _destinations is null ||
                DateTimeOffset.Now - _loadedAt > TimeSpan.FromMinutes(_opt.LocationCacheMinutes))
            {
                _sources = await _mim.GetSearchSourcesAsync(ct);
                _destinations = await _mim.GetSendToDestinationsAsync(ct);
                _loadedAt = DateTimeOffset.Now;
            }
            return (_sources, _destinations);
        }
        finally { _lock.Release(); }
    }

    /// <summary>
    /// Resolves the job's source (DCM, search sources), staging AE (DCM, send-to), staging list (RPL, search sources) and destination
    /// (RPL, send-to). Always refreshes the lists first, so a job is checked against current MIM configuration.
    /// </summary>
    /// <param name="job">The parsed job naming the four locations.</param>
    /// <param name="ct">Cancels the MIM calls.</param>
    /// <returns>The resolved locations; check <see cref="ResolvedLocations.Errors"/> before use (failed entries are null).</returns>
    /// <exception cref="MimApiException">MIM could not be reached.</exception>
    public async Task<ResolvedLocations> ResolveAsync(JobDefinition job, CancellationToken ct)
    {
        var (sources, destinations) = await GetAllAsync(ct, refresh: true);
        var r = new ResolvedLocations();
        r.Source = Resolve(sources, job.Source, "DCM", "--source (search sources)", r);
        r.Staging = Resolve(destinations, job.StagingAe, "DCM", "--staging-ae (send-to destinations)", r);
        r.StagingList = Resolve(sources, job.StagingList, "RPL", "--staging-list (search sources)", r);
        r.Destination = Resolve(destinations, job.Destination, "RPL", "--destination (send-to destinations)", r);
        return r;
    }

    /// <summary>Matches by uniqueId (if a GUID is given), AE title (DCM) or patient list name (RPL).</summary>
    /// <param name="list">Locations to search.</param>
    /// <param name="reference">A GUID (matched to uniqueId), an AE title (DCM) or a patient list name (RPL); compared ignoring case.</param>
    /// <param name="type">Location type to consider, DCM or RPL.</param>
    /// <param name="role">Directive label used in error text, for example "--destination (send-to destinations)".</param>
    /// <param name="r">Receives an error message when there is not exactly one match; null to suppress errors.</param>
    /// <returns>A copy of the single matching location (duplicates with the same uniqueId count once), or null when there are none or several.</returns>
    public static DataLocation? Resolve(IEnumerable<DataLocation> list, string reference, string type, string role, ResolvedLocations? r)
    {
        var candidates = list.Where(l => string.Equals(l.Type, type, StringComparison.OrdinalIgnoreCase)).ToList();
        List<DataLocation> matches;
        if (Guid.TryParse(reference, out _))
            matches = candidates.Where(l => string.Equals(l.UniqueId, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        else if (type == "DCM")
            matches = candidates.Where(l => string.Equals(l.AeTitle, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        else
            matches = candidates.Where(l => string.Equals(l.PatientListName, reference, StringComparison.OrdinalIgnoreCase)).ToList();

        matches = matches.GroupBy(l => l.UniqueId ?? Guid.NewGuid().ToString()).Select(g => g.First()).ToList();

        if (matches.Count == 1) return matches[0].Clone();
        if (r is null) return null;

        if (matches.Count == 0)
            r.Errors.Add($"{role}: no {type} location named '{reference}' is available to MIM Assistant.");
        else
            r.Errors.Add($"{role}: '{reference}' matches {matches.Count} {type} locations " +
                         $"({string.Join(", ", matches.Select(m => m.UniqueId))}); use the uniqueId instead.");
        return null;
    }
}
