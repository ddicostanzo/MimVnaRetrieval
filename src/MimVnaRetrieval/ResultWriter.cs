using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval;

/// <summary>
/// Writes, into the Completed folder (readable by the submitter group), two UTF-8 files without a byte-order mark, named after the zero-padded 6-digit job ID and the job name:
/// <list type="bullet">
/// <item><description><c>{jobId}_{jobName}.requests.csv</c>: one row per request, no MRN (join on <c>request_id</c>). Columns:
/// <c>request_id, line, reference_date, window_start, window_end, status, matched_studies, selected_series, message</c>.</description></item>
/// <item><description><c>{jobId}_{jobName}.series.csv</c>: every series considered, selected or not, with the reason. Columns:
/// <c>request_id, study_date, study_instance_uid, series_instance_uid, modality, study_description, series_description, selected (1 or 0), reason, copy_status, mim_copy_job_id</c>.</description></item>
/// </list>
/// and moves the original job file (which contains MRNs) into the service-only Archive folder.
/// Dates are <c>yyyy-MM-dd</c>. Text fields are CSV-escaped, and a value that starts with <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, tab or carriage return
/// gets a leading apostrophe so a spreadsheet does not run it as a formula. Each CSV is written to a <c>.tmp</c> file and renamed over the target.
/// </summary>
public sealed class ResultWriter
{
    private readonly ServiceOptions _opt;
    private readonly Repository _repo;
    private readonly ILogger<ResultWriter> _log;

    /// <summary>Creates the writer.</summary>
    /// <param name="opt">Service settings; <c>CompletedPath</c> and <c>ArchivePath</c> are used.</param>
    /// <param name="repo">Source of the result rows; also told when the results are written.</param>
    /// <param name="log">Logger.</param>
    public ResultWriter(IOptions<ServiceOptions> opt, Repository repo, ILogger<ResultWriter> log)
    {
        _opt = opt.Value;
        _repo = repo;
        _log = log;
    }

    /// <summary>Writes both CSV files for a finished job (replacing any earlier copies), moves the original job file from processing into the archive folder with
    /// the prefix <c>{jobId}_</c> when it still exists, then marks the results as written in the database. Failures (I/O, SQL) propagate; nothing is marked written, so the caller retries the whole step.</summary>
    /// <param name="job">The finished job; <c>JobId</c>, <c>JobName</c> and <c>ProcessingFilePath</c> are used.</param>
    /// <param name="ct">Cancels the database calls and file writes.</param>
    /// <returns>A task that completes when the results are written and recorded.</returns>
    public async Task WriteAsync(JobRecord job, CancellationToken ct)
    {
        var stem = Path.Combine(_opt.CompletedPath, $"{job.JobId:D6}_{job.JobName}");
        var enc = new UTF8Encoding(false);

        var requests = await _repo.GetResultRowsAsync(job.JobId, ct);
        var sb = new StringBuilder();
        sb.AppendLine("request_id,line,reference_date,window_start,window_end,status,matched_studies,selected_series,message");
        foreach (var r in requests)
            sb.AppendLine(string.Join(",", Csv(r.RequestId), r.LineNumber.ToString(CultureInfo.InvariantCulture),
                D(r.ReferenceDate), D(r.WindowStart), D(r.WindowEnd), r.Status,
                r.MatchedStudyCount?.ToString(CultureInfo.InvariantCulture) ?? "",
                r.SelectedSeriesCount?.ToString(CultureInfo.InvariantCulture) ?? "", Csv(r.Message)));
        await WriteAtomicAsync(stem + ".requests.csv", sb.ToString(), enc, ct);

        var series = await _repo.GetManifestRowsAsync(job.JobId, ct);
        sb.Clear();
        sb.AppendLine("request_id,study_date,study_instance_uid,series_instance_uid,modality,study_description,series_description,selected,reason,copy_status,mim_copy_job_id");
        foreach (var s in series)
            sb.AppendLine(string.Join(",", Csv(s.RequestId), s.StudyDate is null ? "" : D(s.StudyDate.Value),
                Csv(s.StudyInstanceUid), Csv(s.SeriesInstanceUid), Csv(s.Modality), Csv(s.StudyDescription),
                Csv(s.SeriesDescription), s.Selected ? "1" : "0", s.Reason, s.CopyStatus ?? "", s.CopyMimJobId ?? ""));
        await WriteAtomicAsync(stem + ".series.csv", sb.ToString(), enc, ct);

        string? movedTo = null;
        if (File.Exists(job.ProcessingFilePath))
            movedTo = JobFileArchive.Move(job.ProcessingFilePath, _opt.ArchivePath, $"{job.JobId:D6}_");

        await _repo.MarkResultsWrittenAsync(job.JobId, movedTo, ct);
        _log.LogInformation("Results for job {JobId} written to {Stem}.*", job.JobId, stem);
    }

    /// <summary>Writes to a temporary file and renames it, so submitters never open a half-written result.</summary>
    private static async Task WriteAtomicAsync(string path, string content, Encoding enc, CancellationToken ct)
    {
        var tmp = path + ".tmp";
        await File.WriteAllTextAsync(tmp, content, enc, ct);
        File.Move(tmp, path, overwrite: true);
    }

    private static string D(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// CSV-escapes a value and neutralises spreadsheet formula injection: values starting with = + - @ tab or CR
    /// are prefixed with an apostrophe (OWASP CSV injection guidance). A value containing a comma, double quote, LF or CR is then wrapped in double quotes with embedded quotes doubled.
    /// </summary>
    /// <param name="s">The raw field value; null or empty gives an empty field.</param>
    /// <returns>The text to place in a CSV field.</returns>
    internal static string Csv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if ("=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
