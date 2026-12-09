using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval;

/// <summary>
/// Validates the "Service" settings at startup so a bad value stops the service with a clear message instead of
/// failing silently later (e.g. MaxConcurrentRetrievals = 0 would mean no job ever runs).
/// Rules: minimums on the numeric settings (see each <see cref="ServiceOptions"/> property); <c>MaxWindowDays</c> at most 3650; the five data
/// folders set and distinct (full paths, ignoring case); <c>JobFileExtension</c> starting with '.'; each of the four allow-lists holding at least one non-blank entry.
/// </summary>
public sealed class ServiceOptionsValidator : IValidateOptions<ServiceOptions>
{
    /// <summary>Checks the "Service" settings and collects every problem rather than stopping at the first.</summary>
    /// <param name="name">The options instance name (unused).</param>
    /// <param name="o">The bound settings to check.</param>
    /// <returns>Success, or a failure listing one message per violated rule.</returns>
    public ValidateOptionsResult Validate(string? name, ServiceOptions o)
    {
        var errors = new List<string>();
        void AtLeast(string prop, int value, int min)
        {
            if (value < min) errors.Add($"Service:{prop} must be at least {min} (is {value}).");
        }

        AtLeast(nameof(o.FilePollSeconds), o.FilePollSeconds, 1);
        AtLeast(nameof(o.FileStableSeconds), o.FileStableSeconds, 0);
        AtLeast(nameof(o.EnginePollSeconds), o.EnginePollSeconds, 1);
        AtLeast(nameof(o.MaxConcurrentRetrievals), o.MaxConcurrentRetrievals, 1);
        AtLeast(nameof(o.MaxConcurrentCopies), o.MaxConcurrentCopies, 1);
        AtLeast(nameof(o.MaxWindowDays), o.MaxWindowDays, 0);
        AtLeast(nameof(o.MaxMergedWindowDays), o.MaxMergedWindowDays, 1);
        AtLeast(nameof(o.MaxRowsPerJob), o.MaxRowsPerJob, 1);
        AtLeast(nameof(o.MaxSeriesPerCopyRequest), o.MaxSeriesPerCopyRequest, 1);
        AtLeast(nameof(o.MaxSubmitAttempts), o.MaxSubmitAttempts, 1);
        AtLeast(nameof(o.ReconcileGraceMinutes), o.ReconcileGraceMinutes, 1);
        AtLeast(nameof(o.CopyNoSeriesRetryMinutes), o.CopyNoSeriesRetryMinutes, 1);
        AtLeast(nameof(o.RetrievalStallMinutes), o.RetrievalStallMinutes, 1);
        AtLeast(nameof(o.CopyStallMinutes), o.CopyStallMinutes, 1);
        if (o.MaxWindowDays > 3650) errors.Add($"Service:MaxWindowDays must be at most 3650 (is {o.MaxWindowDays}).");

        var folders = o.DataFolders.ToList();
        if (folders.Any(string.IsNullOrWhiteSpace))
            errors.Add("Service:InboxPath, ProcessingPath, CompletedPath, RejectedPath and ArchivePath must all be set.");
        else if (folders.Select(f => Path.GetFullPath(f).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).Count() != folders.Count)
            errors.Add("Service:InboxPath, ProcessingPath, CompletedPath, RejectedPath and ArchivePath must be five different folders.");

        if (string.IsNullOrWhiteSpace(o.JobFileExtension) || !o.JobFileExtension.StartsWith('.'))
            errors.Add("Service:JobFileExtension must start with '.' (e.g. \".mimjob\").");

        // An empty allow-list rejects every job; fail at startup instead.
        foreach (var (prop, list) in new[]
                 {
                     (nameof(o.AllowedSources), o.AllowedSources), (nameof(o.AllowedStagingAes), o.AllowedStagingAes),
                     (nameof(o.AllowedStagingLists), o.AllowedStagingLists), (nameof(o.AllowedDestinations), o.AllowedDestinations)
                 })
            if (list.All(string.IsNullOrWhiteSpace))
                errors.Add($"Service:{prop} is empty, so every job would be rejected. List at least one allowed name.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Validates the "MimApi" settings at startup: https base URL, token file set, request timeout at least 1 second, HTTP timeout greater than the request timeout,
/// non-negative cache minutes, and a well-formed certificate thumbprint when one is given.</summary>
public sealed class MimApiOptionsValidator : IValidateOptions<MimApiOptions>
{
    /// <summary>Checks the "MimApi" settings and collects every problem rather than stopping at the first.</summary>
    /// <param name="name">The options instance name (unused).</param>
    /// <param name="o">The bound settings to check.</param>
    /// <returns>Success, or a failure listing one message per violated rule.</returns>
    public ValidateOptionsResult Validate(string? name, MimApiOptions o)
    {
        var errors = new List<string>();
        if (!Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            errors.Add($"MimApi:BaseUrl must be an absolute https URL (is '{o.BaseUrl}').");
        if (string.IsNullOrWhiteSpace(o.TokenFile))
            errors.Add("MimApi:TokenFile must be set.");
        if (o.RequestTimeoutSeconds < 1)
            errors.Add($"MimApi:RequestTimeoutSeconds must be at least 1 (is {o.RequestTimeoutSeconds}).");
        if (o.HttpTimeoutSeconds <= o.RequestTimeoutSeconds)
            errors.Add($"MimApi:HttpTimeoutSeconds ({o.HttpTimeoutSeconds}) must exceed RequestTimeoutSeconds ({o.RequestTimeoutSeconds}), " +
                       "or the client gives up before MIM answers and every slow transfer becomes UNKNOWN.");
        if (o.LocationCacheMinutes < 0)
            errors.Add($"MimApi:LocationCacheMinutes must not be negative (is {o.LocationCacheMinutes}).");
        if (!string.IsNullOrWhiteSpace(o.TrustedCertificateThumbprint) && !CertificatePin.IsWellFormed(o.TrustedCertificateThumbprint))
            errors.Add("MimApi:TrustedCertificateThumbprint must be a SHA-256 (64 hex digits, preferred) or SHA-1 (40 hex digits) thumbprint.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>Explicit server-certificate pin used only when normal chain validation fails. A 64-hex-digit thumbprint is a SHA-256 hash of the certificate
/// (preferred); a 40-hex-digit one is a legacy SHA-1 hash.</summary>
public static class CertificatePin
{
    private static readonly Regex Hex = new("^[0-9A-Fa-f]+$", RegexOptions.Compiled);

    /// <summary>Cleans a thumbprint for comparison by removing spaces, colons and the invisible left-to-right mark (U+200E) that copying from the Windows
    /// certificate dialog can add, then trimming.</summary>
    /// <param name="thumbprint">The configured thumbprint; may be null.</param>
    /// <returns>The cleaned text; empty when <paramref name="thumbprint"/> is null.</returns>
    public static string Normalize(string? thumbprint) =>
        (thumbprint ?? "").Replace(" ", "").Replace(":", "").Replace("‎", "").Trim();

    /// <summary>True for a 64-hex-digit SHA-256 or 40-hex-digit SHA-1 thumbprint (spaces/colons allowed).</summary>
    /// <param name="thumbprint">The thumbprint to check; may be null.</param>
    /// <returns>True when the normalized text has exactly 64 or 40 hexadecimal digits.</returns>
    public static bool IsWellFormed(string? thumbprint)
    {
        var t = Normalize(thumbprint);
        return (t.Length == 64 || t.Length == 40) && Hex.IsMatch(t);
    }

    /// <summary>Compares the certificate against a SHA-256 (64 digits) or legacy SHA-1 (40 digits) thumbprint, chosen by length, ignoring case.</summary>
    /// <param name="cert">The server certificate presented during the TLS handshake.</param>
    /// <param name="thumbprint">The configured thumbprint; may be null.</param>
    /// <returns>True when the thumbprint is well formed and equals the certificate's hash; false otherwise, including a malformed thumbprint.</returns>
    public static bool Matches(X509Certificate2 cert, string? thumbprint)
    {
        var t = Normalize(thumbprint);
        if (!IsWellFormed(t)) return false;
        var actual = t.Length == 64 ? cert.GetCertHashString(HashAlgorithmName.SHA256) : cert.GetCertHashString();
        return string.Equals(actual, t, StringComparison.OrdinalIgnoreCase);
    }
}
