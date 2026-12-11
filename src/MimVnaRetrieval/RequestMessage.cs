using System.Text;
using System.Text.RegularExpressions;

namespace MimVnaRetrieval;

/// <summary>
/// Pure composer for a request's message (no database). It builds the unlisted-series warning of a finished copy,
/// appends warnings while they fit, and past the limit replaces every warning by one summary sentence. It recognises
/// warnings, and its own summary, only by an anchored regex over the whole sentence; everything else is "other text"
/// and is kept as written, except that the spaces around a removed sentence, and at either end, become one space or
/// none. Messages hold counts and modality codes only, never UIDs or patient data. Once modalities are merged into
/// "n other modalities", later totals for a modality inside that entry are approximate: its new series are counted
/// under its own label while its earlier ones stay in the merged entry. k and the sum of the counts stay exact.
/// </summary>
internal static class RequestMessage
{
    /// <summary>The length of the <c>Message</c> column of a request.</summary>
    internal const int MaxLength = 1000;

    private const string Ellipsis = "…";
    private const string UnknownModality = "unknown modality";
    private const string OtherModalities = "other modalities";

    // On the failure path, the summary is shrunk (folding modalities into "other modalities" sooner) so that at least this
    // much of the lead and other text survives next to it.
    private const int MinLeadRoom = 200;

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
        @"(?<!\S)(?<k>[0-9]{1,9}) (?:copy lists|copies list) fewer series than requested \(unlisted: (?<items>" + Items +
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
        return Fold(parsed, parsed.Other, limit, limit);
    }

    /// <summary>Composes the message of a request that failed or was cancelled: the lead first, then its other text, then its warnings.</summary>
    /// <param name="lead">The failure or cancel sentence, for example "1 of 3 copy transfers failed: ..." or "Job cancelled.".</param>
    /// <param name="existing">The request's current message; null or empty for none.</param>
    /// <param name="limit">The longest message allowed (<see cref="MaxLength"/>).</param>
    /// <returns>
    /// The lead, the other text, then the warnings in full when nothing is summarised and all of it fits. Otherwise the
    /// warnings (and any summary) become one summary, and the lead plus the other text are cut as one string, at the end,
    /// ending in an ellipsis. The summary takes the room it needs except the first 200 characters of the lead and other
    /// text: if it would leave less, its least frequent modalities are folded into "other modalities" sooner. The result
    /// is never longer than <paramref name="limit"/>.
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
        // Keep the head whole (plus its space) when it is short, else MinLeadRoom characters plus "… ".
        var reserve = head.Length <= MinLeadRoom ? head.Length + 1 : MinLeadRoom + 2;
        return Fold(parsed, head, limit, limit - reserve);
    }

    // The result when the warnings become one summary: "<other> <summary>", the other text cut to the space left. The
    // summary aims at summaryTarget characters (see BuildSummary); the result is never longer than limit.
    private static string Fold(Parsed parsed, string other, int limit, int summaryTarget)
    {
        if (!parsed.HasSummary && parsed.Warnings.Count == 0)
            return other.Length <= limit ? other : Ellipsize(other, limit);

        var summary = BuildSummary(parsed.Count, parsed.Totals, summaryTarget, limit);
        if (other.Length == 0)
            return summary;
        if (other.Length + 1 + summary.Length <= limit)
            return other + " " + summary;
        var cut = Cut(other, limit - summary.Length - 2).TrimEnd();
        return cut.Length == 0 ? summary : cut + Ellipsis + " " + summary;
    }

    // "<k> copies list fewer series ... trail." with the totals sorted ordinal by label. If the summary is longer than
    // target, the least frequent groups are merged into one "other modalities" entry, keeping k and the sum of the
    // counts; an "other modalities" entry parsed back from an earlier merge always joins that merged entry. If even the
    // fully merged form is longer than target it is used as long as it fits limit (cut to limit as a last resort).
    private static string BuildSummary(long k, List<(string Label, long Count)> totals, int target, int limit)
    {
        var summary = Format(k, totals);
        if (summary.Length <= target)
            return summary;

        var merged = totals.Where(t => IsOtherModalities(t.Label)).Sum(t => t.Count);
        var byWeight = totals.Where(t => !IsOtherModalities(t.Label))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Label, StringComparer.Ordinal).ToList();
        for (var keep = byWeight.Count - 1; keep >= 0; keep--)
        {
            var shown = byWeight.Take(keep).ToList();
            shown.Add((OtherModalities, merged + byWeight.Skip(keep).Sum(t => t.Count)));
            summary = Format(k, shown);
            if (summary.Length <= target)
                return summary;
        }
        return summary.Length <= limit ? summary : Cut(summary, limit);
    }

    private static bool IsOtherModalities(string label) =>
        string.Equals(label, OtherModalities, StringComparison.OrdinalIgnoreCase);

    // The regex also accepts "1 copies list", which builds before the singular wrote.
    private static string Format(long k, IEnumerable<(string Label, long Count)> totals) =>
        $"{k} {(k == 1 ? "copy lists" : "copies list")} fewer series than requested (unlisted: " +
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
