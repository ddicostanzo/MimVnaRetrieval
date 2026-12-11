using System.Text;
using System.Text.RegularExpressions;

namespace MimVnaRetrieval;

/// <summary>
/// Pure composer for a request's message (no database). It builds the unlisted-series warning of a finished copy,
/// appends warnings while they fit, and past the limit replaces every warning by one summary sentence. It recognises
/// warnings, and its own summary, only by an anchored regex over the whole sentence; everything else is "other text"
/// and is kept as written. Messages hold counts and modality codes only, never UIDs or patient data.
/// </summary>
internal static class RequestMessage
{
    /// <summary>The length of the <c>Message</c> column of a request.</summary>
    internal const int MaxLength = 1000;

    private const string Ellipsis = "…";
    private const string UnknownModality = "unknown modality";

    private const string WarningHead = "MIM job history lists ";
    private const string WarningMid = " of ";
    private const string WarningTail = " series; verify the unlisted series at the destination (unlisted: ";

    // One "<count> <label>" entry. A label is [A-Za-z0-9 _-], non-empty, with no space at either end.
    private const string Item = @"[0-9]{1,9} [A-Za-z0-9_-](?:[A-Za-z0-9 _-]*[A-Za-z0-9_-])?";
    private const string Items = "(?:" + Item + ")(?:, " + Item + ")*";

    private static readonly Regex WarningSentence = new(
        @"(?<!\S)" + Regex.Escape(WarningHead) + "[0-9]{1,9}" + Regex.Escape(WarningMid) + "[0-9]{1,9}" +
        Regex.Escape(WarningTail) + "(?<items>" + Items + @")\)\.(?!\S)",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    private static readonly Regex SummarySentence = new(
        @"(?<!\S)(?<k>[0-9]{1,9}) copies list fewer series than requested \(unlisted: (?<items>" + Items +
        @")\); see COPY_SERIES_UNLISTED in the audit trail\.(?!\S)",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    // A non-empty, cut-short start of a warning sentence: the remainder of the text from a word boundary to its end.
    private static readonly Regex Fragment = new(
        "^(?:" + ProperPrefix(WarningHead) + "|" + Regex.Escape(WarningHead) + "(?:[0-9]{1,9}(?:" + ProperPrefix(WarningMid) + "|" +
        Regex.Escape(WarningMid) + "(?:[0-9]{1,9}(?:" + ProperPrefix(WarningTail) + "|" + Regex.Escape(WarningTail) +
        "(?:" + "(?:" + Item + ", )*(?:[0-9]*|[0-9]{1,9} [A-Za-z0-9 _-]*|" + Item + ",?|" + Item + @"\)))?)?)?)?)?)\z",
        RegexOptions.CultureInvariant);

    /// <summary>The warning for a finished copy whose job history leaves out some series: counts and modalities, no UIDs.</summary>
    /// <param name="listed">How many of the copy's series MIM's job history lists.</param>
    /// <param name="total">How many series the copy was asked to move.</param>
    /// <param name="unlistedModalities">The modality of each unlisted series; null or empty becomes "unknown modality".
    /// Each label is reduced to <c>[A-Za-z0-9 _-]</c> and trimmed so the sentence stays parseable; labels are grouped
    /// ignoring case, shown as first seen and sorted ordinal.</param>
    /// <returns>The warning sentence, ending in a full stop.</returns>
    internal static string UnlistedWarning(int listed, int total, IEnumerable<string?> unlistedModalities)
    {
        var byModality = string.Join(", ", unlistedModalities
            .Select(CleanLabel)
            .GroupBy(m => m, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Count()} {g.Key}"));
        return $"{WarningHead}{listed}{WarningMid}{total}{WarningTail}{byModality}).";
    }

    /// <summary>Adds a copy warning to a request's message.</summary>
    /// <param name="existing">The current message; null or empty for none.</param>
    /// <param name="warning">A sentence from <see cref="UnlistedWarning"/>.</param>
    /// <param name="limit">The longest message allowed (<see cref="MaxLength"/>).</param>
    /// <returns>
    /// <c>existing + " " + warning</c> (the warning alone for an empty message) when the message holds no summary and the
    /// result fits. Otherwise every warning and any earlier summary are folded into one summary sentence placed after the
    /// other text, which is cut (ending in an ellipsis) if the summary would not fit next to it. A trailing cut-off
    /// warning left by an older build is dropped first.
    /// </returns>
    internal static string Append(string? existing, string warning, int limit)
    {
        var kept = DropFragment(existing ?? "");
        var combined = Join(kept, warning);
        var parsed = Parse(combined);
        if (!parsed.HasSummary && combined.Length <= limit)
            return combined;
        return Fold(parsed, parsed.Other, limit);
    }

    /// <summary>Composes the message of a request whose copies failed: the lead first, then its other text, then its warnings.</summary>
    /// <param name="lead">The failure sentence, for example "1 of 3 copy transfers failed: ...".</param>
    /// <param name="existing">The request's current message; null or empty for none.</param>
    /// <param name="limit">The longest message allowed (<see cref="MaxLength"/>).</param>
    /// <returns>
    /// The lead, the other text, then the warnings in full when nothing is summarised and all of it fits. Otherwise the
    /// warnings (and any summary) become one summary that keeps its room, and the lead plus the other text are cut as one
    /// string, at the end, ending in an ellipsis. The result is never longer than <paramref name="limit"/>.
    /// </returns>
    internal static string WithFailureLead(string lead, string? existing, int limit)
    {
        var parsed = Parse(DropFragment(existing ?? ""));
        var head = Join(lead, parsed.Other);
        if (!parsed.HasSummary)
        {
            var full = Join(head, string.Join(" ", parsed.Warnings));
            if (full.Length <= limit)
                return full;
            if (parsed.Warnings.Count == 0)
                return Ellipsize(full, limit);
        }
        return Fold(parsed, head, limit);
    }

    // The result when the warnings become one summary: "<other> <summary>", the other text cut to the space left.
    private static string Fold(Parsed parsed, string other, int limit)
    {
        if (!parsed.HasSummary && parsed.Warnings.Count == 0)
            return other.Length <= limit ? other : Ellipsize(other, limit);

        var summary = BuildSummary(parsed.Count, parsed.Totals, limit);
        if (other.Length == 0)
            return summary;
        if (other.Length + 1 + summary.Length <= limit)
            return other + " " + summary;
        var room = limit - summary.Length - 2;
        return room < 0 ? summary : Cut(other, room) + Ellipsis + " " + summary;
    }

    // "<k> copies list fewer series ... trail." with the totals sorted ordinal by label. If even the summary alone is too
    // long, the least frequent groups are merged into one "other modalities" entry, keeping k and the sum of the counts.
    private static string BuildSummary(long k, List<(string Label, long Count)> totals, int limit)
    {
        var summary = Format(k, totals);
        if (summary.Length <= limit)
            return summary;

        var byWeight = totals.OrderByDescending(t => t.Count).ThenBy(t => t.Label, StringComparer.Ordinal).ToList();
        for (var keep = byWeight.Count - 1; keep >= 0; keep--)
        {
            var shown = byWeight.Take(keep).ToList();
            shown.Add(("other modalities", byWeight.Skip(keep).Sum(t => t.Count)));
            summary = Format(k, shown);
            if (summary.Length <= limit)
                return summary;
        }
        return Cut(summary, limit);
    }

    private static string Format(long k, IEnumerable<(string Label, long Count)> totals) =>
        $"{k} copies list fewer series than requested (unlisted: " +
        string.Join(", ", totals.OrderBy(t => t.Label, StringComparer.Ordinal).Select(t => $"{t.Count} {t.Label}")) +
        "); see COPY_SERIES_UNLISTED in the audit trail.";

    // Splits a message into the warnings and summaries it holds (in message order) and the text around them.
    private static Parsed Parse(string text)
    {
        var found = new List<(int Index, int Length, long K, string Items, string? Warning)>();
        foreach (Match m in WarningSentence.Matches(text))
            found.Add((m.Index, m.Length, 1, m.Groups["items"].Value, m.Value));
        var hasSummary = false;
        foreach (Match m in SummarySentence.Matches(text))
        {
            hasSummary = true;
            found.Add((m.Index, m.Length, long.Parse(m.Groups["k"].Value), m.Groups["items"].Value, null));
        }
        if (found.Count == 0)
            return new Parsed(text, false, 0, [], []);
        found.Sort((a, b) => a.Index.CompareTo(b.Index));

        var pieces = new List<string>();
        var warnings = new List<string>();
        var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var totals = new List<(string Label, long Count)>();
        long k = 0;
        var pos = 0;
        foreach (var f in found)
        {
            pieces.Add(text[pos..f.Index]);
            pos = f.Index + f.Length;
            k += f.K;
            if (f.Warning is not null)
                warnings.Add(f.Warning);
            foreach (var entry in f.Items.Split(", "))
            {
                var space = entry.IndexOf(' ');
                var count = long.Parse(entry[..space]);
                var label = entry[(space + 1)..];
                if (labels.TryGetValue(label, out var at))
                    totals[at] = (totals[at].Label, totals[at].Count + count);
                else
                {
                    labels[label] = totals.Count;
                    totals.Add((label, count));
                }
            }
        }
        pieces.Add(text[pos..]);
        var other = string.Join(" ", pieces.Select(p => p.Trim()).Where(p => p.Length > 0));
        return new Parsed(other, hasSummary, k, totals, warnings);
    }

    // Removes a trailing cut-off warning (and the space before it), left by an older build's 1000-character cut. Only a
    // message at that cut can end in one, so shorter text is returned unchanged: other text ending in "MIM" keeps it.
    private static string DropFragment(string text)
    {
        if (text.Length < MaxLength)
            return text;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != 'M' || (i > 0 && !char.IsWhiteSpace(text[i - 1])))
                continue;
            if (Fragment.IsMatch(text.AsSpan(i)))
                return text[..i].TrimEnd();
        }
        return text;
    }

    private static string CleanLabel(string? label)
    {
        var sb = new StringBuilder();
        foreach (var c in label ?? "")
            if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or ' ' or '_' or '-')
                sb.Append(c);
        var cleaned = sb.ToString().Trim();
        return cleaned.Length == 0 ? UnknownModality : cleaned;
    }

    private static string Join(string first, string second) =>
        first.Length == 0 ? second : second.Length == 0 ? first : first + " " + second;

    // The text cut to the limit, the last character being the ellipsis.
    private static string Ellipsize(string text, int limit) =>
        text.Length <= limit ? text : Cut(text, limit - 1) + Ellipsis;

    // The first n characters, without leaving half of a surrogate pair at the end.
    private static string Cut(string text, int n)
    {
        if (n <= 0)
            return "";
        if (n >= text.Length)
            return text;
        return char.IsHighSurrogate(text[n - 1]) ? text[..(n - 1)] : text[..n];
    }

    // A regex for the non-empty strings that are shorter than s and start it: (?:a|ab|abc) for "abcd".
    private static string ProperPrefix(string s) =>
        "(?:" + string.Join("|", Enumerable.Range(1, s.Length - 1).Select(n => Regex.Escape(s[..n]))) + ")";

    private sealed record Parsed(string Other, bool HasSummary, long Count, List<(string Label, long Count)> Totals, List<string> Warnings);
}
