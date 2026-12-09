using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MimVnaRetrieval;

/// <summary>
/// The valid values of the --selection directive: how a request chooses among the studies found in its window.
/// Stored upper case in mvr.Job.SelectionRule and applied by <see cref="SelectionEngine"/>.
/// </summary>
public static class SelectionRules
{
    /// <summary>ALL_MATCHES: copy every eligible study in the window.</summary>
    public const string AllMatches = "ALL_MATCHES";
    /// <summary>CLOSEST_STUDY: copy only the one eligible study whose date is closest to the reference date (ties: on or before it, then earliest time, then Study UID).</summary>
    public const string ClosestStudy = "CLOSEST_STUDY";
    /// <summary>REVIEW_IF_MULTIPLE (the default): copy the study if exactly one is eligible; with more than one the request goes to REVIEW_REQUIRED and nothing is copied.</summary>
    public const string ReviewIfMultiple = "REVIEW_IF_MULTIPLE";
    /// <summary>All three rule names, used to validate the directive and to list the choices in the error message.</summary>
    public static readonly string[] All = { AllMatches, ClosestStudy, ReviewIfMultiple };
}

/// <summary>A parsed and validated .mimjob file.</summary>
public sealed class JobDefinition
{
    /// <summary>--job-name (required): 1 to 64 characters from letters, digits, '.', '_' and '-'.</summary>
    public string JobName { get; set; } = "";
    /// <summary>--owner (required): free text up to 128 characters. Supplied by the submitter; it is not an authenticated identity.</summary>
    public string Owner { get; set; } = "";
    /// <summary>--description (optional): up to 512 characters; null when omitted or blank.</summary>
    public string? Description { get; set; }
    /// <summary>--protocol (optional): up to 64 characters, for example an IRB or project number; null when omitted or blank.</summary>
    public string? Protocol { get; set; }
    /// <summary>--source: the VNA location to retrieve from, as a name or uniqueId. Defaults to ServiceOptions.DefaultSource; must be on AllowedSources (case ignored).</summary>
    public string Source { get; set; } = "";
    /// <summary>--staging-ae: the receiving AE that retrievals are sent to. Defaults to ServiceOptions.DefaultStagingAe; must be on AllowedStagingAes (case ignored).</summary>
    public string StagingAe { get; set; } = "";
    /// <summary>--staging-list: the MIM patient list that holds the retrieved series until they are copied. Defaults to ServiceOptions.DefaultStagingList; must be on AllowedStagingLists (case ignored).</summary>
    public string StagingList { get; set; } = "";
    /// <summary>--destination (required): the MIM location the selected series are copied to. Must be on AllowedDestinations and must not equal <see cref="StagingList"/> (both compared ignoring case, as written).</summary>
    public string Destination { get; set; } = "";
    /// <summary>
    /// --final-op: COPY (the default) or MOVE, upper-cased. MOVE deletes the series from the staging list, so it is refused unless
    /// ServiceOptions.AllowMoveFromStaging is true, and always refused when the staging list as written matches ServiceOptions.ClinicalStagingLists.
    /// </summary>
    public string FinalOperation { get; set; } = "COPY";
    /// <summary>--window-days: days either side of each reference date (inclusive) in which studies are searched. Default 15; a whole number from 0 to ServiceOptions.MaxWindowDays, digits only (no sign).</summary>
    public int WindowDays { get; set; } = 15;
    /// <summary>--modalities (required): upper-case DICOM modality codes of 2 to 8 letters. The directive may separate them with commas, semicolons, backslashes or spaces; duplicates are dropped and the first-seen order is kept.</summary>
    public List<string> Modalities { get; } = new();
    /// <summary>--exclude-series: terms (up to 64 characters each, separated by semicolons) that exclude a series whose description contains the term, ignoring case. Empty when the directive is omitted.</summary>
    public List<string> ExcludeSeries { get; } = new();
    /// <summary>--selection, upper-cased: one of <see cref="SelectionRules.All"/>. Defaults to REVIEW_IF_MULTIPLE.</summary>
    public string SelectionRule { get; set; } = SelectionRules.ReviewIfMultiple;
    /// <summary>--on-row-error, lower-cased: "reject" (the default; any bad row rejects the whole file) or "skip" (bad rows are dropped and reported as warnings). It affects row errors only; directive and header errors always reject the file.</summary>
    public string OnRowError { get; set; } = "reject";
    /// <summary>--max-concurrent: most VNA retrievals of this job active at once. Null when omitted (only the global limit applies); a whole number of at least 1, reduced with a warning to ServiceOptions.MaxConcurrentRetrievals when larger.</summary>
    public int? MaxConcurrent { get; set; }
    /// <summary>The valid data rows, in file order. Skipped rows are not included.</summary>
    public List<JobRow> Rows { get; } = new();
}

/// <summary>
/// One validated data row of a job file: a request for one patient around one reference date. The MRN is kept as written (case preserved)
/// but is compared ignoring letter case everywhere (decision 2026-12-04): window planning, Patient ID checks and reconciliation.
/// </summary>
/// <param name="LineNumber">1-based line number in the submitted file, used in error messages.</param>
/// <param name="RequestId">request_id: 1 to 64 characters from letters, digits, '.', '_' and '-'; unique within the file, ignoring case.</param>
/// <param name="Mrn">mrn: 1 to 32 ASCII letters or digits (PHI). Anything else, such as 9.07953E+08 produced by a spreadsheet, is a row error.</param>
/// <param name="ReferenceDate">reference_date: strict yyyy-MM-dd, not after the server's current date and not before <see cref="JobFileParser.MinReferenceDate"/> (1900-01-01). Date only, no time.</param>
/// <param name="StudyDescriptionContains">study_description_contains: text the study description must contain (ignoring case); at most 128 characters, null when blank or absent.</param>
/// <param name="Comment">comment: free text of at most 256 characters, null when blank or absent.</param>
public sealed record JobRow(
    int LineNumber,
    string RequestId,
    string Mrn,
    DateTime ReferenceDate,
    string? StudyDescriptionContains,
    string? Comment);

/// <summary>The outcome of parsing a job file: the job (when parsing got far enough), the errors that reject it, warnings, and the number of rows skipped.</summary>
public sealed class JobParseResult
{
    /// <summary>The parsed job. Null when any error was found before the data rows were read (format line, directives, allow-lists or header). Otherwise it is set even when <see cref="Errors"/> holds row errors or row-count errors, so check <see cref="IsValid"/> first.</summary>
    public JobDefinition? Job { get; set; }
    /// <summary>Problems that reject the file, written for submitters. Row errors start with "Line N:". They must not echo MRNs.</summary>
    public List<string> Errors { get; } = new();
    /// <summary>Notes that do not reject the file: skipped rows (with --on-row-error=skip), an --exclude-series term containing ' #' (a space then '#', which looks like an inline comment), and a --max-concurrent that was lowered. Intake audits them as JOB_WARNING.</summary>
    public List<string> Warnings { get; } = new();
    /// <summary>Number of rows dropped because of errors under --on-row-error=skip.</summary>
    public int SkippedRows { get; set; }
    /// <summary>True when a job was produced and there are no errors, so the file can be accepted.</summary>
    public bool IsValid => Job is not null && Errors.Count == 0;
}

/// <summary>
/// Parses the SLURM-style job file:
///   line 1     #!MIMJOB v1
///   directives #MIM --key=value   (or  #MIM --key value)
///   comments   # anything
///   data       CSV header line, then one row per request
/// This is the clinical-input boundary: everything a submitter types is checked here before any MIM call is made.
/// A directive value may be wrapped in double quotes. Directive keys, directive values that name a choice, the format line,
/// allow-list entries and column names are matched ignoring case; MRNs keep their case but are compared ignoring it (decision 2026-12-04).
/// </summary>
public static class JobFileParser
{
    /// <summary>The required first non-blank line, "#!MIMJOB v1" (compared ignoring case after trimming).</summary>
    public const string FormatLine = "#!MIMJOB v1";

    private static readonly Regex NameRx = new(@"^[A-Za-z0-9._-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex MrnRx = new(@"^[A-Za-z0-9]{1,32}$", RegexOptions.Compiled);
    private static readonly Regex NearMissDirectiveRx = new(@"^#\s*mim\s*--", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ModalityRx = new(@"^[A-Z]{2,8}$", RegexOptions.Compiled);

    private static readonly HashSet<string> KnownDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "job-name", "owner", "description", "protocol",
        "source", "staging-ae", "staging-list", "destination", "final-op",
        "window-days", "modalities", "exclude-series", "selection",
        "on-row-error", "max-concurrent"
    };

    /// <summary>
    /// Earliest accepted reference_date. Older values are almost always typos (e.g. 0225 for 2025) and would otherwise
    /// fail much later: DateTime.AddDays underflows near year 1, and SQL 'datetime' parameters start at 1753.
    /// 1900 minus the largest window still lands well inside the SQL range.
    /// </summary>
    public static readonly DateTime MinReferenceDate = new(1900, 1, 1);

    private static readonly string[] RequiredColumns = { "request_id", "mrn", "reference_date" };
    private static readonly string[] OptionalColumns = { "study_description_contains", "comment" };

    /// <summary>Largest accepted job file. Far above MaxRowsPerJob rows; guards against reading huge files into memory.</summary>
    public const int MaxFileBytes = 10 * 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Decodes a job file exactly as the service does (the CLI 'validate' uses the same method). Only UTF-8 is
    /// accepted (a UTF-8 BOM is fine): UTF-16 and ANSI files would otherwise decode to garbage or U+FFFD and then
    /// silently fail to match study descriptions. Returns null with an <paramref name="error"/> for submitters.
    /// </summary>
    /// <param name="bytes">The raw file contents.</param>
    /// <param name="error">Set to a submitter-facing message when decoding fails (file larger than <see cref="MaxFileBytes"/>, UTF-16 byte order mark, or bytes that are not valid UTF-8); otherwise null.</param>
    /// <returns>The text without any UTF-8 byte order mark, or null when <paramref name="error"/> is set.</returns>
    public static string? Decode(byte[] bytes, out string? error)
    {
        error = null;
        if (bytes.Length > MaxFileBytes)
        {
            error = $"The file is larger than {MaxFileBytes / (1024 * 1024)} MB.";
            return null;
        }
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            error = "The file is saved as UTF-16 (Unicode). Save it as 'CSV UTF-8' or UTF-8 text and submit it again.";
            return null;
        }
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try
        {
            return StrictUtf8.GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException)
        {
            error = "The file is not valid UTF-8 (it looks like ANSI/Windows-1252). Save it as 'CSV UTF-8' or UTF-8 text and submit it again.";
            return null;
        }
    }

    /// <summary>
    /// Parses and validates the text of a job file. Bad input never throws: problems are collected in <see cref="JobParseResult.Errors"/>.
    /// Line 1 (first non-blank) must be the format line. Lines starting "#MIM " or "#MIM" and a tab (case ignored) are directives and must come
    /// before the CSV header; "#MIM--x" or "# MIM --x" is an error, not a comment; any other '#' line is a comment. Blank lines and lines made only of
    /// commas (spreadsheet padding) are skipped. The first remaining line is the CSV header (names lower-cased); every later line is a row.
    /// A file saved by a spreadsheet is accepted as if written in a text editor: every line up to and including the header goes through
    /// <see cref="UnpadSpreadsheetLine"/>. Empty fields at the end of a row past the header's width are ignored only when the file shows a
    /// spreadsheet's uniform padding: every line from the format line to the header (as written) has the same number of fields W, W is more
    /// than the header's column count, and the row has exactly W fields. Otherwise a row with extra fields is an error, so a typed row with one
    /// comma too many, or a header with a stray trailing comma, never shifts a value into another column.
    /// Lines after the header are taken as written: a '#' line there is a comment and a quoted "#..." cell is a data row.
    /// Directive keys are case-insensitive, each may appear once, and unknown keys are errors. See <see cref="JobDefinition"/> for each directive's rule.
    /// The required header columns are request_id, mrn and reference_date; the optional ones are study_description_contains and comment; duplicate or
    /// unknown columns are errors. A row must have exactly as many fields as the header. The file also fails with no valid rows or with more than
    /// ServiceOptions.MaxRowsPerJob rows (counted after any skipping). Dates are checked against the server's local current date.
    /// </summary>
    /// <param name="text">The decoded file text (see <see cref="Decode"/>). Line endings may be CRLF, LF or CR.</param>
    /// <param name="opt">Server settings: allow-lists, defaults, limits and the MOVE rules.</param>
    /// <returns>The result. <see cref="JobParseResult.Job"/> is null if parsing stopped early; use <see cref="JobParseResult.IsValid"/> to decide.</returns>
    public static JobParseResult Parse(string text, ServiceOptions opt)
    {
        var result = new JobParseResult();
        var directives = new Dictionary<string, (string Value, int Line)>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        string[]? header = null;
        int headerLine = 0;
        int paddedHeaderWidth = 0;
        int preHeaderWidth = -1;          // field count shared by every line before the header, as written
        bool uniformPadding = true;
        bool sawFormatLine = false;
        var dataLines = new List<(int Line, string Text)>();

        for (int i = 0; i < lines.Length; i++)
        {
            int ln = i + 1;
            string raw = lines[i].Trim().TrimStart('\uFEFF');
            if (raw.Length == 0) continue;
            // Rows that are only commas/whitespace (Excel exports trailing empty rows like ",,,,").
            if (raw.All(ch => ch == ',' || char.IsWhiteSpace(ch))) continue;
            // Lines up to the header are read without spreadsheet padding; data rows keep their fields as written.
            string line = header is null ? UnpadSpreadsheetLine(raw) : raw;
            if (header is null)
            {
                int width = SplitCsv(raw, out _).Length;
                if (preHeaderWidth < 0) preHeaderWidth = width;
                else if (width != preHeaderWidth) uniformPadding = false;
            }

            if (!sawFormatLine)
            {
                if (!string.Equals(line, FormatLine, StringComparison.OrdinalIgnoreCase))
                {
                    result.Errors.Add($"Line {ln}: the first non-blank line must be '{FormatLine}'.");
                    return result;
                }
                sawFormatLine = true;
                continue;
            }

            if (line.StartsWith("#MIM ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("#MIM\t", StringComparison.OrdinalIgnoreCase))
            {
                if (header is not null)
                {
                    result.Errors.Add($"Line {ln}: #MIM directives must appear before the CSV header.");
                    continue;
                }
                ParseDirective(line, ln, directives, result);
                continue;
            }

            if (NearMissDirectiveRx.IsMatch(line))
            {
                // e.g. "#MIM--window-days=30" or "# MIM --selection=...": would otherwise be ignored as a comment.
                result.Errors.Add($"Line {ln}: looks like a directive but is not written '#MIM --key=value' (one space after #MIM).");
                continue;
            }

            if (line.StartsWith('#')) continue; // comment

            if (header is null)
            {
                header = SplitCsv(line, out var err).Select(h => h.ToLowerInvariant()).ToArray();
                if (err is not null) result.Errors.Add($"Line {ln}: {err}");
                headerLine = ln;
                // The header line was counted with the lines before it above; padding is trusted only if they all agree.
                paddedHeaderWidth = uniformPadding && preHeaderWidth > header.Length ? preHeaderWidth : header.Length;
                continue;
            }

            dataLines.Add((ln, line));
        }

        if (!sawFormatLine)
        {
            result.Errors.Add($"File is empty or missing the '{FormatLine}' line.");
            return result;
        }

        var job = BuildDefinition(directives, opt, result);
        if (header is null)
        {
            result.Errors.Add("No data section found. Add a CSV header line after the #MIM directives.");
            return result;
        }

        ValidateHeader(header, headerLine, result);
        if (result.Errors.Count > 0) return result;

        ParseRows(job, header, paddedHeaderWidth, dataLines, opt, result);

        if (job.Rows.Count == 0)
            result.Errors.Add("The data section contains no valid rows.");
        if (job.Rows.Count > opt.MaxRowsPerJob)
            result.Errors.Add($"The job has {job.Rows.Count} rows; the limit is {opt.MaxRowsPerJob}. Split it into smaller jobs.");

        result.Job = job;
        return result;
    }

    private static void ParseDirective(string line, int ln, Dictionary<string, (string, int)> directives, JobParseResult result)
    {
        string body = line.Substring(4).Trim();
        if (!body.StartsWith("--", StringComparison.Ordinal))
        {
            result.Errors.Add($"Line {ln}: directives must look like '#MIM --key=value'.");
            return;
        }
        body = body.Substring(2);

        int eq = body.IndexOf('=');
        int ws = body.IndexOfAny(new[] { ' ', '\t' });
        string key, value;
        if (eq > 0 && (ws < 0 || eq < ws)) { key = body[..eq]; value = body[(eq + 1)..]; }
        else if (ws > 0) { key = body[..ws]; value = body[(ws + 1)..]; }
        else { key = body; value = ""; }

        key = key.Trim().ToLowerInvariant();
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];

        if (!KnownDirectives.Contains(key))
        {
            result.Errors.Add($"Line {ln}: unknown directive '--{key}'.");
            return;
        }
        if (directives.ContainsKey(key))
        {
            result.Errors.Add($"Line {ln}: directive '--{key}' appears more than once.");
            return;
        }
        directives[key] = (value, ln);
    }

    private static JobDefinition BuildDefinition(Dictionary<string, (string Value, int Line)> d, ServiceOptions opt, JobParseResult r)
    {
        string? Get(string k) => d.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v.Value) ? v.Value : null;
        string Required(string k)
        {
            var v = Get(k);
            if (v is null) r.Errors.Add($"Missing required directive --{k}.");
            return v ?? "";
        }

        var job = new JobDefinition
        {
            JobName = Required("job-name"),
            Owner = Required("owner"),
            Description = Get("description"),
            Protocol = Get("protocol"),
            Source = Get("source") ?? opt.DefaultSource,
            StagingAe = Get("staging-ae") ?? opt.DefaultStagingAe,
            StagingList = Get("staging-list") ?? opt.DefaultStagingList,
            Destination = Required("destination"),
        };

        if (job.JobName.Length > 0 && !NameRx.IsMatch(job.JobName))
            r.Errors.Add("--job-name may contain only letters, digits, '.', '_' and '-' (max 64).");
        if (job.Owner.Length > 128) r.Errors.Add("--owner is longer than 128 characters.");
        if (job.Description?.Length > 512) r.Errors.Add("--description is longer than 512 characters.");
        if (job.Protocol?.Length > 64) r.Errors.Add("--protocol is longer than 64 characters.");

        CheckAllowed("source", job.Source, opt.AllowedSources, r);
        CheckAllowed("staging-ae", job.StagingAe, opt.AllowedStagingAes, r);
        CheckAllowed("staging-list", job.StagingList, opt.AllowedStagingLists, r);
        CheckAllowed("destination", job.Destination, opt.AllowedDestinations, r);
        if (job.Destination.Length > 0 && string.Equals(job.Destination, job.StagingList, StringComparison.OrdinalIgnoreCase))
            r.Errors.Add("--destination must be different from the staging list.");

        var op = (Get("final-op") ?? "COPY").ToUpperInvariant();
        if (op != "COPY" && op != "MOVE") r.Errors.Add("--final-op must be COPY or MOVE.");
        else if (op == "MOVE" && !opt.AllowMoveFromStaging)
            r.Errors.Add("--final-op=MOVE is disabled on this server (it deletes the series from the staging list).");
        else if (op == "MOVE" && opt.ClinicalStagingLists.Any(c => string.Equals(c, job.StagingList, StringComparison.OrdinalIgnoreCase)))
            // The staging list may already have held these series before retrieval (clinical use). MOVE would
            // delete the clinical copy, and the API cannot tell pre-existing series from newly retrieved ones.
            r.Errors.Add($"--final-op=MOVE is never allowed from the clinical list '{job.StagingList}'.");
        job.FinalOperation = op;

        var wd = Get("window-days");
        if (wd is null) job.WindowDays = 15;
        else if (!int.TryParse(wd, NumberStyles.None, CultureInfo.InvariantCulture, out var w) || w < 0 || w > opt.MaxWindowDays)
            r.Errors.Add($"--window-days must be a whole number from 0 to {opt.MaxWindowDays}.");
        else job.WindowDays = w;

        var mods = Required("modalities");
        foreach (var m in mods.Split(new[] { ',', ';', '\\', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var up = m.ToUpperInvariant();
            if (!ModalityRx.IsMatch(up)) r.Errors.Add($"--modalities: '{m}' is not a DICOM modality code.");
            else if (!job.Modalities.Contains(up)) job.Modalities.Add(up);
        }

        var ex = Get("exclude-series");
        if (ex is not null)
        {
            foreach (var term in ex.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (term.Length > 64) r.Errors.Add($"--exclude-series: '{term}' is longer than 64 characters.");
                else job.ExcludeSeries.Add(term);
                if (term.Contains(" #", StringComparison.Ordinal))
                    r.Warnings.Add($"--exclude-series: '{term}' contains '#'. Inline comments are not supported; the text is used as part of the term.");
            }
        }

        var sel = (Get("selection") ?? SelectionRules.ReviewIfMultiple).ToUpperInvariant();
        if (!SelectionRules.All.Contains(sel)) r.Errors.Add($"--selection must be one of {string.Join(", ", SelectionRules.All)}.");
        job.SelectionRule = sel;

        var onErr = (Get("on-row-error") ?? "reject").ToLowerInvariant();
        if (onErr != "reject" && onErr != "skip") r.Errors.Add("--on-row-error must be 'reject' or 'skip'.");
        job.OnRowError = onErr;

        var mc = Get("max-concurrent");
        if (mc is not null)
        {
            if (!int.TryParse(mc, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
                r.Errors.Add("--max-concurrent must be a whole number of at least 1.");
            else
            {
                if (n > opt.MaxConcurrentRetrievals)
                    r.Warnings.Add($"--max-concurrent={n} exceeds the server limit; {opt.MaxConcurrentRetrievals} will be used.");
                job.MaxConcurrent = Math.Min(n, opt.MaxConcurrentRetrievals);
            }
        }

        return job;
    }

    private static void CheckAllowed(string key, string value, List<string> allowed, JobParseResult r)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (allowed.Count == 0)
        {
            r.Errors.Add($"--{key}: no allowed values are configured on this server (Service:Allowed... in appsettings.json).");
            return;
        }
        if (!allowed.Any(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase)))
            r.Errors.Add($"--{key}: '{value}' is not on this server's allow-list ({string.Join(", ", allowed)}).");
    }

    private static void ValidateHeader(string[] header, int ln, JobParseResult r)
    {
        var dupes = header.GroupBy(h => h).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupes.Count > 0) r.Errors.Add($"Line {ln}: duplicate column(s): {string.Join(", ", dupes)}.");

        foreach (var req in RequiredColumns)
            if (!header.Contains(req)) r.Errors.Add($"Line {ln}: required column '{req}' is missing.");

        foreach (var h in header)
            if (!RequiredColumns.Contains(h) && !OptionalColumns.Contains(h))
                r.Errors.Add($"Line {ln}: unknown column '{h}'. Allowed: {string.Join(", ", RequiredColumns.Concat(OptionalColumns))}.");
    }

    private static void ParseRows(JobDefinition job, string[] header, int paddedHeaderWidth, List<(int Line, string Text)> dataLines,
                                  ServiceOptions opt, JobParseResult r)
    {
        int Col(string name) => Array.IndexOf(header, name);
        int iId = Col("request_id"), iMrn = Col("mrn"), iDate = Col("reference_date");
        int iDesc = Col("study_description_contains"), iComment = Col("comment");
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool skip = job.OnRowError == "skip";
        int unpaddedRows = 0;

        foreach (var (ln, text) in dataLines)
        {
            var rowErrors = new List<string>();
            var f = SplitCsv(text, out var csvErr);
            // Spreadsheet padding after the last column: only in a uniformly padded file, and only for a row padded to exactly that width.
            if (csvErr is null && f.Length > header.Length && f.Length == paddedHeaderWidth && f.Skip(header.Length).All(string.IsNullOrWhiteSpace))
            {
                f = f.Take(header.Length).ToArray();
                unpaddedRows++;
            }
            if (csvErr is not null) rowErrors.Add(csvErr);
            else if (f.Length != header.Length) rowErrors.Add($"expected {header.Length} fields, found {f.Length}");

            string id = "", mrn = "";
            DateTime refDate = default;
            string? desc = null, comment = null;

            if (rowErrors.Count == 0)
            {
                id = f[iId];
                mrn = f[iMrn];
                if (!NameRx.IsMatch(id)) rowErrors.Add($"request_id '{id}' must be 1-64 letters, digits, '.', '_' or '-'");
                else if (!seenIds.Add(id)) rowErrors.Add($"request_id '{id}' is duplicated");

                if (!MrnRx.IsMatch(mrn)) rowErrors.Add("mrn must be 1-32 letters/digits (check for spreadsheet formatting such as 9.07953E+08)");

                if (!DateTime.TryParseExact(f[iDate], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out refDate))
                    rowErrors.Add($"reference_date '{f[iDate]}' must be yyyy-MM-dd");
                else if (refDate.Date > DateTime.Today)
                    rowErrors.Add("reference_date is in the future");
                else if (refDate.Date < MinReferenceDate)
                    rowErrors.Add($"reference_date '{f[iDate]}' is before {MinReferenceDate:yyyy-MM-dd}; check for a typo");

                if (iDesc >= 0 && f[iDesc].Length > 0)
                {
                    desc = f[iDesc];
                    if (desc.Length > 128) rowErrors.Add("study_description_contains is longer than 128 characters");
                }
                if (iComment >= 0 && f[iComment].Length > 0)
                {
                    comment = f[iComment];
                    if (comment.Length > 256) rowErrors.Add("comment is longer than 256 characters");
                }
            }

            if (rowErrors.Count > 0)
            {
                var msg = $"Line {ln}: {string.Join("; ", rowErrors)}.";
                if (skip) { r.Warnings.Add("Skipped " + msg); r.SkippedRows++; }
                else r.Errors.Add(msg);
                continue;
            }

            job.Rows.Add(new JobRow(ln, id, mrn, refDate.Date, desc, comment));
        }

        // A row typed by hand with an unquoted comma and a trailing comma has the same shape as a padded spreadsheet row, so it cannot be told
        // apart and rejected. Say that padding was removed so a submitter who edited the file by hand can check their values.
        if (unpaddedRows > 0)
            r.Warnings.Add($"Spreadsheet padding (empty fields after the last column) was removed from {unpaddedRows} row(s). " +
                           "If you edited this file in a text editor after saving it from a spreadsheet, check that no value contains an unquoted comma.");
    }

    /// <summary>
    /// Undoes what a spreadsheet such as Excel does to a non-data line when it saves a CSV: removes the commas (and spaces or tabs) it pads the
    /// line with up to the widest row, and unwraps a line it saved as one quoted cell because the cell held a comma or a quote
    /// (<c>"#MIM --modalities=MR,CT",,</c> becomes <c>#MIM --modalities=MR,CT</c>). A line whose first cell is quoted and starts with '#' is a
    /// directive or comment that the spreadsheet split at its commas, so its cells are joined back with commas exactly as they were, spaces
    /// included (<c>"#MIM --description=""a"," b"""</c> becomes <c>#MIM --description="a, b"</c>). Excel quotes only the cells that need it, so
    /// the later cells may be unquoted. Any other line of several quoted cells is left as it is.
    /// </summary>
    /// <param name="line">One line of the file, without its line ending.</param>
    /// <returns>The line as it would have been written in a text editor.</returns>
    public static string UnpadSpreadsheetLine(string line)
    {
        var t = line.TrimEnd(',', ' ', '\t');
        if (t.Length > 1 && t[0] == '"')
        {
            var f = SplitCsvCore(t, trim: false, out var err);
            if (err is null && ((f.Length == 1 && t[^1] == '"') || f[0].TrimStart().StartsWith('#')))
                return string.Join(",", f).Trim().TrimEnd(',', ' ', '\t');
        }
        return t;
    }

    /// <summary>RFC 4180 field splitting for a single line (no embedded line breaks). Fields are separated by commas.</summary>
    /// <param name="line">One CSV line.</param>
    /// <param name="error">Set to a message when a quoted field is not closed; otherwise null.</param>
    /// <returns>The fields, always at least one. Every field is trimmed, quoted ones too. A quote opens a quoted field only at the start of a field (after any spaces), and "" inside quotes is a literal quote; a quote in the middle of an unquoted field is kept as text.</returns>
    public static string[] SplitCsv(string line, out string? error) => SplitCsvCore(line, trim: true, out error);

    // trim: false keeps every field exactly as written (spaces inside and around values), dropping only the quotes themselves
    // and spaces before an opening quote.
    private static string[] SplitCsvCore(string line, bool trim, out string? error)
    {
        error = null;
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int k = 0; k < line.Length; k++)
        {
            char c = line[k];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (k + 1 < line.Length && line[k + 1] == '"') { sb.Append('"'); k++; }
                    else inQuotes = false;
                }
                else sb.Append(c);
            }
            else if (c == '"' && sb.ToString().Trim().Length == 0) { sb.Clear(); inQuotes = true; } // opening quote only at field start
            else if (c == ',') { fields.Add(trim ? sb.ToString().Trim() : sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }

        if (inQuotes) error = "unterminated quoted field (values may not span lines)";
        fields.Add(trim ? sb.ToString().Trim() : sb.ToString());
        return fields.ToArray();
    }
}

/// <summary>
/// Merges overlapping or adjacent ±N-day windows per MRN (letter case ignored) and modality into single VNA retrievals,
/// so that one transfer serves several requests of the same patient.
/// </summary>
public static class WindowPlanner
{
    /// <summary>One VNA retrieval: a patient, a modality and an inclusive date range that covers one or more requests.</summary>
    /// <param name="Mrn">The MRN as written in the first row of the patient's group (rows are grouped ignoring letter case).</param>
    /// <param name="Modality">The DICOM modality code to retrieve.</param>
    /// <param name="Start">First study date of the range (inclusive).</param>
    /// <param name="End">Last study date of the range (inclusive).</param>
    /// <param name="RequestIds">The request_ids this retrieval serves, in the order they were merged.</param>
    public sealed record PlannedRetrieval(string Mrn, string Modality, DateTime Start, DateTime End, List<string> RequestIds);

    /// <summary>Plans the VNA retrievals for a job: one per patient and modality per group of merged windows.</summary>
    /// <param name="job">The validated job: its rows, modalities and window-days.</param>
    /// <param name="maxMergedDays">Most days a merged retrieval may span, measured as end minus start (ServiceOptions.MaxMergedWindowDays). A single request's own window is never split, even if it is longer than this.</param>
    /// <returns>The retrievals, grouped by modality (job order) and then patient. Each request appears in one retrieval per modality. A request's window is its reference date minus and plus window-days; windows of one patient and modality are sorted by start and merged while the next starts no later than the day after the current end and the merged span stays within <paramref name="maxMergedDays"/>.</returns>
    public static List<PlannedRetrieval> Plan(JobDefinition job, int maxMergedDays)
    {
        var plan = new List<PlannedRetrieval>();
        foreach (var modality in job.Modalities)
        {
            // MRN letter case is ignored, matching how MIM's Patient ID is compared (decision 2026-12-04).
            foreach (var patient in job.Rows.GroupBy(r => r.Mrn, StringComparer.OrdinalIgnoreCase))
            {
                var windows = patient
                    .Select(r => (Start: r.ReferenceDate.AddDays(-job.WindowDays), End: r.ReferenceDate.AddDays(job.WindowDays), r.RequestId))
                    .OrderBy(w => w.Start).ThenBy(w => w.End);

                PlannedRetrieval? current = null;
                foreach (var w in windows)
                {
                    if (current is not null && w.Start <= current.End.AddDays(1))
                    {
                        var mergedEnd = w.End > current.End ? w.End : current.End;
                        if ((mergedEnd - current.Start).TotalDays <= maxMergedDays)
                        {
                            current.RequestIds.Add(w.RequestId);
                            current = current with { End = mergedEnd };
                            continue;
                        }
                    }
                    if (current is not null) plan.Add(current);
                    current = new PlannedRetrieval(patient.Key, modality, w.Start, w.End, new List<string> { w.RequestId });
                }
                if (current is not null) plan.Add(current);
            }
        }
        return plan;
    }
}
