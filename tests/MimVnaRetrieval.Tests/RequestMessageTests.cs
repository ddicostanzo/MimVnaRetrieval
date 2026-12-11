using System.Text;
using System.Text.RegularExpressions;

namespace MimVnaRetrieval.Tests;

/// <summary>The pure request-message composer: the cleaned unlisted-series warning, appending, summarising and the failure lead.</summary>
public sealed class RequestMessageTests
{
    private const int Limit = 1000;
    private const string Ellipsis = "…";

    private static string W(int listed, int total, params string?[] missing) =>
        RequestMessage.UnlistedWarning(listed, total, missing);

    private static string Summary(int k, string totals) =>
        $"{k} {(k == 1 ? "copy lists" : "copies list")} fewer series than requested (unlisted: {totals}); see COPY_SERIES_UNLISTED in the audit trail.";

    private static readonly Regex SummaryPattern =
        new(@"(?<k>[0-9]+) (?:copy lists|copies list) fewer series than requested \(unlisted: (?<items>[^)]*)\)");

    private static int SummaryCount(string message) => SummaryPattern.Matches(message).Count;

    /// <summary>k and the sum of the counts in the message's one summary.</summary>
    private static (long K, long Series) SummaryNumbers(string message)
    {
        var m = SummaryPattern.Match(message);
        Assert.True(m.Success, "no summary in: " + message);
        var series = m.Groups["items"].Value.Split(", ").Sum(e => long.Parse(e[..e.IndexOf(' ')]));
        return (long.Parse(m.Groups["k"].Value), series);
    }

    private static int WarningCount(string message) =>
        Regex.Matches(message, @"MIM job history lists [0-9]+ of [0-9]+ series; verify the unlisted series at the destination \(unlisted: [^)]*\)\.").Count;

    /// <summary>Folds many warnings one after another, the way the engine appends them.</summary>
    private static string AppendAll(string? start, IEnumerable<string> warnings)
    {
        var message = start;
        foreach (var w in warnings)
            message = RequestMessage.Append(message, w, Limit);
        return message ?? "";
    }

    // ---- UnlistedWarning ------------------------------------------------------------------

    [Fact]
    public void Warning_keeps_the_format_from_the_copy_warning_change()
    {
        Assert.Equal(
            "MIM job history lists 3 of 6 series; verify the unlisted series at the destination (unlisted: 2 CT, 1 MR).",
            W(3, 6, "MR", "CT", "CT"));
    }

    [Fact]
    public void Warning_groups_ignoring_case_shows_the_first_seen_label_and_sorts_ordinal()
    {
        // Groups: "ct" (first seen, 2), "MR" (1), "Zz" (1). Ordinal: uppercase before lowercase, so MR, Zz, ct.
        Assert.Equal(
            "MIM job history lists 0 of 4 series; verify the unlisted series at the destination (unlisted: 1 MR, 1 Zz, 2 ct).",
            W(0, 4, "ct", "Zz", "CT", "MR"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",.)")]
    public void Warning_gives_unknown_modality_for_a_missing_or_empty_label(string? label)
    {
        Assert.Equal(
            "MIM job history lists 0 of 1 series; verify the unlisted series at the destination (unlisted: 1 unknown modality).",
            W(0, 1, label));
    }

    [Theory]
    [InlineData("C,T", "CT")]
    [InlineData("M)R", "MR")]
    [InlineData("P.T", "PT")]
    [InlineData("  RT-DOSE_1 ", "RT-DOSE_1")]
    [InlineData("a; b", "a b")]
    public void Warning_reduces_a_label_to_letters_digits_space_underscore_and_hyphen(string raw, string cleaned)
    {
        Assert.Equal(
            $"MIM job history lists 0 of 1 series; verify the unlisted series at the destination (unlisted: 1 {cleaned}).",
            W(0, 1, raw));
    }

    [Fact]
    public void Warning_groups_labels_that_clean_to_the_same_text()
    {
        Assert.Equal(
            "MIM job history lists 0 of 3 series; verify the unlisted series at the destination (unlisted: 3 CT).",
            W(0, 3, "C,T", "ct", "C.T"));
    }

    // ---- Append: fits ---------------------------------------------------------------------

    [Fact]
    public void Append_gives_the_warning_alone_when_there_is_no_existing_message()
    {
        var w = W(1, 2, "CT");
        Assert.Equal(w, RequestMessage.Append(null, w, Limit));
        Assert.Equal(w, RequestMessage.Append("", w, Limit));
    }

    [Fact]
    public void Append_adds_the_warning_after_a_space_when_it_fits()
    {
        var w1 = W(1, 2, "CT");
        var w2 = W(0, 1, "MR");
        Assert.Equal("Selected 2 series. " + w1, RequestMessage.Append("Selected 2 series.", w1, Limit));
        Assert.Equal("Selected 2 series. " + w1 + " " + w2, RequestMessage.Append("Selected 2 series. " + w1, w2, Limit));
    }

    [Fact]
    public void Append_keeps_a_message_that_lands_exactly_on_the_limit_in_full()
    {
        var w = W(1, 2, "CT");
        var other = new string('x', Limit - w.Length - 1);
        var result = RequestMessage.Append(other, w, Limit);
        Assert.Equal(other + " " + w, result);
        Assert.Equal(Limit, result.Length);
    }

    // ---- Append: summarising --------------------------------------------------------------

    [Fact]
    public void Append_replaces_the_warnings_with_one_summary_once_the_next_would_pass_the_limit()
    {
        // 10 warnings are about 117 characters each, so the 9th or 10th no longer fits.
        var warnings = Enumerable.Range(0, 10).Select(_ => W(1, 2, "CT", "MR", "MR")).ToList();
        var result = AppendAll("Selected 2 series.", warnings);

        Assert.Equal("Selected 2 series. " + Summary(10, "10 CT, 20 MR"), result);
        Assert.True(result.Length <= Limit);
        Assert.Equal(1, SummaryCount(result));
        Assert.Equal(0, WarningCount(result));
    }

    [Fact]
    public void Append_folds_the_warnings_in_full_when_the_new_one_pushes_past_the_limit()
    {
        var w = W(1, 2, "CT");
        var existing = new StringBuilder("Note.");
        while (existing.Length + 1 + w.Length <= Limit)
            existing.Append(' ').Append(w);
        var held = WarningCount(existing.ToString());
        Assert.True(held >= 5);

        var result = RequestMessage.Append(existing.ToString(), w, Limit);

        Assert.Equal("Note. " + Summary(held + 1, $"{held + 1} CT"), result);
    }

    [Fact]
    public void Append_with_an_existing_summary_always_folds_even_when_appending_in_full_would_fit()
    {
        var start = "Note. " + Summary(3, "3 CT");
        var w = W(0, 1, "MR");
        Assert.True(start.Length + 1 + w.Length <= Limit);

        var result = RequestMessage.Append(start, w, Limit);

        Assert.Equal("Note. " + Summary(4, "3 CT, 1 MR"), result);
    }

    [Fact]
    public void Append_updates_k_and_the_totals_of_an_existing_summary_and_keeps_exactly_one_summary()
    {
        var message = "Note. " + Summary(2, "1 CT, 1 MR");
        message = RequestMessage.Append(message, W(0, 3, "CT", "CT", "PT"), Limit);
        message = RequestMessage.Append(message, W(0, 1, "mr"), Limit);

        Assert.Equal("Note. " + Summary(4, "3 CT, 2 MR, 1 PT"), message);
        Assert.Equal(1, SummaryCount(message));
    }

    [Fact]
    public void Summary_of_one_copy_reads_copy_lists_and_parses_back()
    {
        var w = W(0, 1, "CT");
        var one = RequestMessage.Append(new string('o', 990), w, Limit);
        Assert.EndsWith(" 1 copy lists fewer series than requested (unlisted: 1 CT); see COPY_SERIES_UNLISTED in the audit trail.", one);

        var two = RequestMessage.Append("Note. " + Summary(1, "1 CT"), W(0, 1, "MR"), Limit);
        Assert.Equal("Note. " + Summary(2, "1 CT, 1 MR"), two);
    }

    [Fact]
    public void Summary_written_by_an_older_build_as_1_copies_list_still_parses_back()
    {
        var legacy = "1 copies list fewer series than requested (unlisted: 1 CT); see COPY_SERIES_UNLISTED in the audit trail.";

        var result = RequestMessage.Append("Note. " + legacy, W(0, 1, "MR"), Limit);

        Assert.Equal("Note. " + Summary(2, "1 CT, 1 MR"), result);
    }

    [Fact]
    public void Append_puts_a_summary_after_other_text_that_followed_the_warnings()
    {
        // Warnings sit among other text; the summary goes after all of the other text.
        var w = W(0, 1, "CT");
        var existing = "Head. " + w + " Tail.";

        // One character short of holding the full form, so the message folds.
        var folded = RequestMessage.Append(existing, w, existing.Length + w.Length);

        Assert.Equal("Head. Tail. " + Summary(2, "2 CT"), folded);
    }

    [Fact]
    public void Append_totals_group_ignoring_case_show_the_first_seen_label_and_sort_ordinal_by_it()
    {
        // First seen in message order: "ct" (inside the existing summary), then "MR", then "Zz" and "CT" (same group as ct).
        var start = "Note. " + Summary(2, "1 ct, 1 MR");
        var message = RequestMessage.Append(start, W(0, 2, "Zz", "CT"), Limit);

        Assert.Equal("Note. " + Summary(3, "1 MR, 1 Zz, 2 ct"), message);
    }

    [Fact]
    public void Append_summary_totals_equal_the_sum_over_all_warnings_folded_in()
    {
        var warnings = new List<string>();
        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var rng = new Random(11);
        string[] mods = ["CT", "MR", "PT", "RTDOSE", "RTSTRUCT"];
        for (var i = 0; i < 60; i++)
        {
            var missing = Enumerable.Range(0, rng.Next(1, 4)).Select(_ => mods[rng.Next(mods.Length)]).ToArray();
            foreach (var m in missing)
                expected[m] = expected.GetValueOrDefault(m) + 1;
            warnings.Add(W(0, missing.Length, missing));
        }

        var result = AppendAll(null, warnings);

        Assert.Equal(Summary(60, string.Join(", ", expected.Select(e => $"{e.Value} {e.Key}"))), result);
    }

    [Fact]
    public void Append_summarises_labels_cleaned_from_commas_brackets_and_dots_and_the_totals_add_up()
    {
        // 'C,T' -> CT, 'M)R' -> MR, 'P.T' -> PT; each appears in every warning.
        var warnings = Enumerable.Range(0, 12).Select(_ => W(0, 4, "C,T", "M)R", "P.T", "C,T")).ToList();
        foreach (var w in warnings)
            Assert.Equal(1, WarningCount(w));

        var result = AppendAll(null, warnings);

        Assert.Equal(Summary(12, "24 CT, 12 MR, 12 PT"), result);
    }

    // ---- Append: fragments from an older build --------------------------------------------

    /// <summary>Pads "Note…." in front of <paramref name="tail"/> so the message is exactly 1000 characters, as an older build's LEFT(…, 1000) cut left it.</summary>
    private static (string Other, string Message) CutByOlderBuild(string tail)
    {
        var other = "Note" + new string('x', Limit - tail.Length - 5) + ".";
        var message = other + tail;
        Assert.Equal(Limit, message.Length);
        return (other, message);
    }

    [Theory]
    [InlineData("Sent via MIM")]
    [InlineData("Plan M")]
    [InlineData("Staged in MIM job")]
    public void Append_keeps_other_text_that_ends_like_the_start_of_a_warning(string text)
    {
        var w = W(1, 2, "CT");
        Assert.Equal(text + " " + w, RequestMessage.Append(text, w, Limit));
        Assert.Equal("Lead. " + text, RequestMessage.WithFailureLead("Lead.", text, Limit));
    }

    [Theory]
    [InlineData("M")]
    [InlineData("MIM job history lists ")]
    [InlineData("MIM job history lists 3 of")]
    [InlineData("MIM job history lists 3 of 6 series; verify the unlisted series at the destination (unlisted: 2")]
    [InlineData("MIM job history lists 3 of 6 series; verify the unlisted series at the destination (unlisted: 2 CT, ")]
    [InlineData("MIM job history lists 3 of 6 series; verify the unlisted series at the destination (unlisted: 2 CT, 1 M")]
    [InlineData("MIM job history lists 3 of 6 series; verify the unlisted series at the destination (unlisted: 2 CT)")]
    public void Append_drops_a_trailing_fragment_of_the_warning_sentence(string fragment)
    {
        var w1 = W(1, 2, "CT");
        var w2 = W(0, 1, "MR");
        var (other, existing) = CutByOlderBuild(" " + w1 + " " + w1 + " " + fragment);

        var result = RequestMessage.Append(existing, w2, Limit);

        // The fragment is gone; the new warning is appended when it fits, otherwise all three fold into one summary.
        var appended = other + " " + w1 + " " + w1 + " " + w2;
        Assert.Equal(appended.Length <= Limit ? appended : other + " " + Summary(3, "2 CT, 1 MR"), result);
    }

    [Fact]
    public void Append_fragment_adds_nothing_to_k_or_the_totals_when_the_message_folds()
    {
        var w = W(0, 1, "CT");
        var fragment = "MIM job history lists 9 of 9 series; verify the unlisted series at the destination (unlisted: 5 PT, 4 ";
        var (other, existing) = CutByOlderBuild(" " + string.Join(" ", Enumerable.Repeat(w, 8)) + " " + fragment);

        var result = RequestMessage.Append(existing, W(0, 1, "MR"), 900);

        Assert.Equal(other + " " + Summary(9, "8 CT, 1 MR"), result);
    }

    [Fact]
    public void Append_keeps_a_non_fragment_tail_and_a_complete_warning_at_the_end()
    {
        var w = W(1, 2, "CT");
        // A warning is a whole sentence only when followed by a boundary; text that merely starts like one stays.
        var result = RequestMessage.Append("Note. MIM job history lists everything.", w, Limit);
        Assert.Equal("Note. MIM job history lists everything. " + w, result);
    }

    [Fact]
    public void Append_does_not_treat_a_warning_sentence_glued_to_other_text_as_a_warning()
    {
        var glued = "x" + W(1, 2, "CT"); // not preceded by a boundary, so it is other text
        var real = W(0, 1, "PT");
        var w = W(0, 1, "MR");

        var result = RequestMessage.Append(glued + " " + real, w, 300);

        Assert.Equal(glued + " " + Summary(2, "1 MR, 1 PT"), result);
    }

    // ---- Append: cutting other text -------------------------------------------------------

    [Fact]
    public void Append_cuts_long_other_text_and_keeps_the_summary_whole()
    {
        var w = W(1, 2, "CT");
        var other = new string('o', 990);
        var result = RequestMessage.Append(other + " " + w, w, Limit);

        var summary = Summary(2, "2 CT");
        var n = Limit - summary.Length - 2;
        Assert.Equal(other.Substring(0, n) + Ellipsis + " " + summary, result);
        Assert.Equal(Limit, result.Length);
        Assert.EndsWith(summary, result);
    }

    [Fact]
    public void Append_cuts_the_other_text_only_as_far_as_needed()
    {
        var w = W(1, 2, "CT");
        var summary = Summary(2, "2 CT");
        // Other text one character over what fits whole next to the summary: cut by exactly that much plus the ellipsis.
        var other = new string('o', Limit - summary.Length - 1 + 1);
        var result = RequestMessage.Append(other + " " + w, w, Limit);

        Assert.Equal(other.Substring(0, Limit - summary.Length - 2) + Ellipsis + " " + summary, result);
        Assert.Equal(Limit, result.Length);
    }

    [Fact]
    public void Append_does_not_cut_other_text_that_fits_next_to_the_summary()
    {
        var w = W(1, 2, "CT");
        var summary = Summary(2, "2 CT");
        var other = new string('o', Limit - summary.Length - 1);
        var result = RequestMessage.Append(other + " " + w, w, Limit);

        Assert.Equal(other + " " + summary, result);
        Assert.Equal(Limit, result.Length);
        Assert.DoesNotContain(Ellipsis, result);
    }

    [Fact]
    public void Append_drops_the_space_a_cut_ends_on_before_the_ellipsis()
    {
        var w = W(1, 2, "CT");
        var summary = Summary(2, "2 CT");
        var room = Limit - summary.Length - 2;
        // The cut of `room` characters ends on the space between the two words.
        var other = new string('o', room - 1) + " " + new string('p', 100);

        var result = RequestMessage.Append(other + " " + w, w, Limit);

        Assert.Equal(new string('o', room - 1) + Ellipsis + " " + summary, result);
    }

    [Fact]
    public void Append_gives_the_summary_alone_when_no_other_text_survives_the_cut()
    {
        var w = W(1, 2, "CT");
        var summary = Summary(2, "2 CT");

        // Room for "… " and no character of the other text.
        Assert.Equal(summary, RequestMessage.Append("Note. " + w, w, summary.Length + 2));
        Assert.Equal(summary, RequestMessage.Append("Note. " + w, w, summary.Length + 1));
        // Room for one character, which is kept.
        Assert.Equal("N" + Ellipsis + " " + summary, RequestMessage.Append("Note. " + w, w, summary.Length + 3));
    }

    [Fact]
    public void Append_is_never_longer_than_the_limit()
    {
        var w = W(1, 2, "CT");
        foreach (var otherLength in new[] { 0, 1, 500, 880, 899, 900, 901, 950, 999, 1000, 1001, 2000 })
        {
            var other = new string('o', otherLength);
            var result = RequestMessage.Append(other, w, Limit);
            Assert.True(result.Length <= Limit, $"other {otherLength}: {result.Length}");
            Assert.EndsWith(WarningCount(result) == 1 ? w : Summary(1, "1 CT"), result);
        }
    }

    // ---- WithFailureLead ------------------------------------------------------------------

    [Fact]
    public void Lead_comes_first_then_other_text_then_the_warnings_in_full()
    {
        var w1 = W(1, 2, "CT");
        var w2 = W(0, 1, "MR");
        var result = RequestMessage.WithFailureLead("1 of 3 copy transfers failed:", "Note. " + w1 + " Tail. " + w2, Limit);

        Assert.Equal("1 of 3 copy transfers failed: Note. Tail. " + w1 + " " + w2, result);
    }

    [Fact]
    public void Lead_alone_is_the_message_when_there_is_nothing_else()
    {
        Assert.Equal("Lead.", RequestMessage.WithFailureLead("Lead.", null, Limit));
        Assert.Equal("Lead.", RequestMessage.WithFailureLead("Lead.", "", Limit));
    }

    [Fact]
    public void Lead_summarises_the_warnings_when_they_do_not_fit_in_full()
    {
        var warnings = Enumerable.Range(0, 7).Select(_ => W(1, 2, "CT", "MR")).ToList();
        var existing = "Note. " + string.Join(" ", warnings);
        Assert.True(existing.Length <= Limit);

        var result = RequestMessage.WithFailureLead(new string('L', 300), existing, Limit);

        Assert.Equal(new string('L', 300) + " Note. " + Summary(7, "7 CT, 7 MR"), result);
        Assert.True(result.Length <= Limit);
    }

    [Fact]
    public void Lead_keeps_an_existing_summary_even_when_everything_would_fit()
    {
        var result = RequestMessage.WithFailureLead("Lead.", "Note. " + Summary(3, "3 CT"), Limit);

        Assert.Equal("Lead. Note. " + Summary(3, "3 CT"), result);
    }

    [Fact]
    public void Lead_cuts_lead_and_other_text_as_one_string_and_keeps_the_summary_whole()
    {
        var lead = new string('L', 1200);
        var summary = Summary(2, "2 CT");
        var existing = W(1, 2, "CT") + " " + W(1, 2, "CT");

        var result = RequestMessage.WithFailureLead(lead, existing, Limit);

        var n = Limit - summary.Length - 2;
        Assert.Equal(lead.Substring(0, n) + Ellipsis + " " + summary, result);
        Assert.Equal(Limit, result.Length);
    }

    [Fact]
    public void Lead_cuts_across_the_lead_and_the_other_text_at_the_end_of_the_combined_string()
    {
        var lead = new string('L', 600);
        var other = new string('o', 600);
        var summary = Summary(1, "1 CT");

        var result = RequestMessage.WithFailureLead(lead, other + " " + W(0, 1, "CT"), Limit);

        var n = Limit - summary.Length - 2;
        var combined = lead + " " + other;
        Assert.Equal(combined.Substring(0, n) + Ellipsis + " " + summary, result);
        Assert.Equal(Limit, result.Length);
    }

    [Fact]
    public void Lead_without_warnings_is_cut_to_the_limit_ending_in_an_ellipsis()
    {
        var result = RequestMessage.WithFailureLead(new string('L', 1200), "Note.", Limit);

        Assert.Equal(new string('L', Limit - 1) + Ellipsis, result);
        Assert.Equal(Limit, result.Length);
    }

    [Fact]
    public void Lead_drops_a_trailing_fragment_and_counts_nothing_for_it()
    {
        var w = W(1, 2, "CT");
        var (other, existing) = CutByOlderBuild(" " + w + " " + w + " MIM job history lists 4 of");

        var result = RequestMessage.WithFailureLead("Lead.", existing, Limit);

        var full = "Lead. " + other + " " + w + " " + w;
        Assert.True(full.Length <= Limit, "set-up: the lead and both warnings fit once the fragment is gone");
        Assert.Equal(full, result);
    }

    [Fact]
    public void Lead_is_never_longer_than_the_limit()
    {
        var w = W(1, 2, "CT");
        foreach (var leadLength in new[] { 5, 500, 880, 900, 950, 1000, 1500 })
        foreach (var warnings in new[] { 0, 1, 8, 30 })
        {
            var existing = "Note. " + string.Join(" ", Enumerable.Repeat(w, warnings));
            var result = RequestMessage.WithFailureLead(new string('L', leadLength), existing, Limit);
            Assert.True(result.Length <= Limit, $"lead {leadLength}, warnings {warnings}: {result.Length}");
        }
    }

    // ---- Round trip -----------------------------------------------------------------------

    [Fact]
    public void Warnings_built_from_awkward_labels_parse_back_and_the_totals_equal_the_cleaned_counts()
    {
        var warnings = Enumerable.Range(0, 12).Select(_ => W(0, 5, "C,T", "M)R", "P.T", "C,T", "M)R")).ToList();

        var result = AppendAll(null, warnings);

        Assert.Equal(Summary(12, "24 CT, 24 MR, 12 PT"), result);
    }

    [Fact]
    public void Summary_stays_within_the_limit_when_the_totals_alone_are_long()
    {
        // Many distinct labels: the full totals list would not fit, so the tail is folded into one entry.
        var mods = Enumerable.Range(0, 200).Select(i => $"MODALITY{i:D3}").ToArray();
        var result = AppendAll(null, mods.Select(m => W(0, 1, m)));

        Assert.True(result.Length <= Limit);
        Assert.Equal(1, SummaryCount(result));
        Assert.StartsWith("200 copies list fewer series than requested", result);
    }

    [Fact]
    public void Summary_keeps_one_other_modalities_entry_as_later_warnings_fold_in()
    {
        // Once merged, "n other modalities" parses back as a group; later folds add to it instead of adding a second one.
        var mods = Enumerable.Range(0, 200).Select(i => $"MODALITY{i:D3}").ToArray();
        var message = AppendAll(null, mods.Select(m => W(0, 1, m)));
        message = AppendAll(message, Enumerable.Range(0, 50).Select(i => W(0, 2, $"LATE{i:D2}", "CT")));

        Assert.True(message.Length <= Limit);
        Assert.Single(Regex.Matches(message, " other modalities"));
        Assert.Equal((250L, 300L), SummaryNumbers(message));
    }

    [Fact]
    public void Lead_keeps_its_first_200_characters_when_the_summary_alone_would_fill_the_limit()
    {
        // About 45 distinct 16-character labels: the summary alone is close to 1000 characters.
        var mods = Enumerable.Range(0, 45).Select(i => $"LONGMODALITY{i:D4}").ToArray();
        var existing = AppendAll(null, mods.Select(m => W(0, 1, m)));
        Assert.True(existing.Length > 900, $"set-up: the summary alone is {existing.Length} characters");
        var lead = "3 of 4 copy transfers failed: " + new string('r', 400);

        var result = RequestMessage.WithFailureLead(lead, existing, Limit);

        Assert.True(result.Length <= Limit, $"{result.Length}");
        Assert.StartsWith(lead[..200], result);
        Assert.Equal(1, SummaryCount(result));
        Assert.Equal((45L, 45L), SummaryNumbers(result));
    }

    [Fact]
    public void Lead_shorter_than_200_characters_stays_whole_next_to_a_summary_that_would_fill_the_limit()
    {
        var mods = Enumerable.Range(0, 45).Select(i => $"LONGMODALITY{i:D4}").ToArray();
        var existing = AppendAll(null, mods.Select(m => W(0, 1, m)));

        // Every length up to 200, so some lead lands exactly where the summary would leave it one character short.
        for (var n = 30; n <= 200; n++)
        {
            var lead = "1 of 2 copy transfers failed: " + new string('r', n - 30);

            var result = RequestMessage.WithFailureLead(lead, existing, Limit);

            Assert.True(result.StartsWith(lead + " ", StringComparison.Ordinal) && !result.Contains(Ellipsis),
                $"lead {n}: {result}");
            Assert.True(result.Length <= Limit, $"lead {n}: {result.Length}");
            Assert.Equal(1, SummaryCount(result));
            Assert.Equal((45L, 45L), SummaryNumbers(result));
        }
    }
}
