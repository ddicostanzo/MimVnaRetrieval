using System.Text.Json;

namespace MimVnaRetrieval;

/// <summary>
/// Positive evidence for a lost COPY acknowledgement on a qualified exclusive endpoint. MIM 7.4
/// has no caller marker or submission group ID. This inference depends on site-verified one-time
/// coverage of every requested UID across the jobs. An empty result always means manual review.
/// </summary>
internal static class CopyRecovery
{
    private const string Rule = "MIM Assistant API Rule Transfer";

    /// <summary>Returns a deterministic set of finished jobs only for an exact, disjoint partition of the
    /// frozen COPY payload. Rejects incomplete data, conflicting candidates and retries as a group.</summary>
    internal static IReadOnlyList<string> Match(TransferRecord t, JobRecord job, IReadOnlyList<CopySeriesRow> rows,
        IReadOnlyList<MimJobHistory> activity, TimeSpan receiptWindow)
    {
        if (t.Kind != "COPY" || job.FinalOperation != "COPY" || job.CancelRequested ||
            t.SubmittedAt is not { } sent || t.ReconcileAt is not { } deadline ||
            t.ClaimToken is null || string.IsNullOrWhiteSpace(t.Mrn) || t.ExpectedSeriesCount is not > 0)
            return [];

        var expected = rows.Select(r => r.SeriesInstanceUid).ToHashSet(StringComparer.Ordinal);
        if (expected.Count != t.ExpectedSeriesCount || expected.Any(string.IsNullOrWhiteSpace)) return [];

        DataLocation? source, destination;
        try
        {
            source = JsonSerializer.Deserialize<DataLocation>(job.StagingListJson, MimJson.Options);
            destination = JsonSerializer.Deserialize<DataLocation>(job.DestinationJson, MimJson.Options);
            if (!MatchesPayload(t.PayloadJson, source, destination, expected)) return [];
        }
        catch (JsonException) { return []; }
        catch (InvalidOperationException) { return []; }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in activity)
        {
            if (h.RuleName?.StartsWith(Rule, StringComparison.OrdinalIgnoreCase) != true) continue;
            if (!MimTime.TryParse(h.ReceivedTime, out var received) || h.ReceivedTime != MimTime.Format(received))
                return [];
            // The API timestamp is truncated to milliseconds. Do not accept an earlier submission on clock skew.
            if (received < sent || received - sent > receiptWindow || received > deadline) continue;

            var series = h.Series;
            if (series?.Any(s => s is null) == true) return [];
            var relevant = series?.Any(s => expected.Contains(SeriesFields.Get(s, "SeriesInstanceUID") ?? "")) == true;
            var patient = SamePatient(t.Mrn, h.PatientId);
            var route = SameList(source, h.SourceIdentifier) && SameList(destination, h.DestinationIdentifier);
            if (!relevant)
            {
                // A matching empty sibling makes the putative group incomplete. It cannot extend the grace period.
                if (patient && route && (series is not { Count: > 0 } ||
                    series.Any(s => string.IsNullOrWhiteSpace(SeriesFields.Get(s, "SeriesInstanceUID"))))) return [];
                continue;
            }

            if (!patient || !route || h.Status != "FINISHED" || h.PreviousAttempts is { Count: > 0 } ||
                !string.IsNullOrEmpty(h.RuleId) || !Guid.TryParseExact(h.JobId, "D", out var id) ||
                id == Guid.Empty || !ids.Add(id.ToString("D"))) return [];

            foreach (var s in series!)
            {
                var uid = SeriesFields.Get(s, "SeriesInstanceUID");
                if (uid is null || !expected.Contains(uid) || !seen.Add(uid) ||
                    !SamePatient(t.Mrn, SeriesFields.Get(s, "PatientID"))) return [];
            }
        }
        return seen.SetEquals(expected) ? ids.Order(StringComparer.Ordinal).ToArray() : [];
    }

    private static bool SamePatient(string expected, string? observed) =>
        string.Equals(expected.Trim(), observed?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool SameList(DataLocation? expected, DataLocation? observed) =>
        expected?.Type == "RPL" && observed?.Type == "RPL" &&
        Guid.TryParse(expected.ServerId, out var server) && server != Guid.Empty &&
        Guid.TryParse(observed.ServerId, out var other) && server == other &&
        !string.IsNullOrWhiteSpace(expected.PatientListName) &&
        string.Equals(expected.PatientListName, observed.PatientListName, StringComparison.Ordinal) &&
        (expected.UniqueId is null || string.Equals(expected.UniqueId, observed.UniqueId, StringComparison.OrdinalIgnoreCase));

    // Compare the actual bytes' filter semantics with the request links. A partial or stale SQL projection
    // must never redefine which UIDs constituted a complete request.
    private static bool MatchesPayload(string json, DataLocation? source, DataLocation? destination, HashSet<string> expected)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("type", out var operation) || !operation.ValueEquals("COPY")) return false;
        var request = doc.RootElement.Deserialize<TransferRequest>(MimJson.Options);
        if (request?.Type != "COPY" || request.SeriesToMove?.SeriesFilter is not { } group ||
            !SameList(source, request.SeriesToMove.DataLocationIdentifier) || !SameList(destination, request.Destination) ||
            SameList(destination, source) || group.Condition != (expected.Count == 1 ? "AND" : "OR") ||
            group.Filters?.Count != expected.Count) return false;

        var remaining = new HashSet<string>(expected, StringComparer.Ordinal);
        foreach (var filter in group.Filters)
        {
            if (filter is not JsonElement { ValueKind: JsonValueKind.Object } element ||
                !element.TryGetProperty("@type", out var type) || !type.ValueEquals("SeriesFilter") ||
                !element.TryGetProperty("tag", out var tag) || !tag.ValueEquals("SeriesInstanceUID") ||
                !element.TryGetProperty("operator", out var op) || !op.ValueEquals("IS") ||
                !element.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String ||
                !remaining.Remove(value.GetString()!)) return false;
        }
        return remaining.Count == 0;
    }
}
