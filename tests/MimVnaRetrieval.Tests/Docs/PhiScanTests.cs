using MimVnaRetrieval.Tests.Docs;

namespace MimVnaRetrieval.Tests.Docs;

/// <summary>Unit tests of <see cref="PhiScan"/> on small synthetic inputs, including generated-HTML input.</summary>
public class PhiScanTests
{
    private static List<string> Scan(string name, string text) =>
        PhiScan.Scan(new[] { new KeyValuePair<string, string>(name, text) });

    // Synthetic identifier-shaped values are built at run time so that no literal in this file looks like PHI to the
    // repository's pre-commit PHI check (user decision, 2026-12-04). They are made up and identify nobody.
    private static string Digits(int count) => string.Concat(Enumerable.Range(1, count).Select(i => (char)('0' + i % 10)));
    private static readonly string Seven = Digits(7);
    private static readonly string Eight = Digits(8);
    private static readonly string IsoBirth = string.Join("-", "1980", "03", "12");
    private static readonly string UsBirth = string.Join("/", "03", "12", "1980");

    [Fact]
    public void Clean_job_file_passes()
    {
        Assert.Empty(Scan("a.mimjob", "#!MIMJOB v1\nrequest_id,mrn,reference_date\nR1,SYNTH0001,2025-01-15\nR2,synth-2,2025-01-16\nR3,<mrn>,2025-01-17\n"));
    }

    [Fact]
    public void Real_looking_mrn_in_the_mrn_column_is_flagged_and_masked()
    {
        var v = Scan("a.mimjob", "request_id,mrn,reference_date\nR1,SYNTH0001,2025-01-15\nR2,1234567,2025-01-16\n");
        var one = Assert.Single(v);
        Assert.Contains("a.mimjob:3:", one);
        Assert.DoesNotContain("1234567", one);
    }

    [Fact]
    public void Mrn_column_is_found_by_header_in_csv_files_with_other_column_order_and_quotes()
    {
        Assert.Single(Scan("t.csv", "comment,\"MRN\",request_id\nx," + Seven + ",R1\n"));
        Assert.Empty(Scan("t.csv", "comment,MRN,request_id\nx,SYNTH9,R1\n"));
    }

    [Fact]
    public void Comment_lines_and_files_without_an_mrn_header_are_ignored_by_the_column_rule()
    {
        Assert.Empty(Scan("a.mimjob", "#MIM --description=mrn,x\n# " + Seven + "\nrequest_id,reference_date\nR1,2025-01-15\n"));
    }

    [Fact]
    public void Mrn_header_is_the_first_line_with_an_mrn_cell_after_blank_lines_comments_and_MIM_directives()
    {
        // #12 (user decision): the first line with an "mrn" cell is the header, whatever comes before it. A table
        // without an mrn column, followed by a line with an "mrn" cell, turns the column rule on for the lines after it.
        var laterMrnCell = "#!MIMJOB v1\n#MIM --job-name=x\n\n# comment\nrequest_id,reference_date,comment\nR1,2025-01-15,x\nnote,mrn,y\nR2," + Seven + ",z\n";
        Assert.Contains(":8:", Assert.Single(Scan("a.mimjob", laterMrnCell)));
        Assert.Single(Scan("t.csv", laterMrnCell));
        Assert.Single(Scan("g.md", "```text\n" + laterMrnCell + "```\n"));
        Assert.Single(Scan("p.html", "<pre>" + laterMrnCell + "</pre>"));

        // Only the first such line is the header: a later "mrn" cell is data, and the column stays where it was.
        var secondMrnCell = "request_id,mrn\nR1,SYNTH1\nmrn,x\n" + Seven + ",SYNTH2\n";
        Assert.Contains(":3:", Assert.Single(Scan("t.csv", secondMrnCell)));

        // Blank lines, comments and #MIM directives before the header do not count as the header line.
        var headerAfterSkippedLines = "#!MIMJOB v1\n#MIM --description=mrn,x\n\n# note\nrequest_id,mrn\nR1," + Seven + "\n";
        Assert.Single(Scan("a.mimjob", headerAfterSkippedLines));
        Assert.Empty(Scan("a.mimjob", headerAfterSkippedLines.Replace(Seven, "SYNTH0001")));
    }

    [Theory]
    [InlineData("Example rows:")]
    [InlineData("Rows, for example:")]
    [InlineData("\"Quoted prose, with a comma\"")]
    public void A_block_that_opens_with_prose_still_has_its_mrn_column_checked(string prose)
    {
        var block = prose + "\nrequest_id,mrn\nR1," + Seven + "\n";
        Assert.Contains(":3:", Assert.Single(Scan("t.csv", block)));
        Assert.Single(Scan("a.mimjob", block));
        Assert.Single(Scan("g.md", "# G\n\n```text\n" + block + "```\n"));
        Assert.Single(Scan("p.html", "<pre>" + block + "</pre>"));
        Assert.Empty(Scan("t.csv", block.Replace(Seven, "SYNTH1")));
        Assert.Equal(1, Count(("t.csv", block), ("g.md", "```csv\n" + block + "```\n"))["g.md"]);
    }

    [Fact]
    public void Fenced_csv_and_text_blocks_in_markdown_are_checked_but_other_languages_are_not()
    {
        var bad = "```csv\nrequest_id,mrn\nR1,5550001\n```\n";
        Assert.Single(Scan("g.md", bad));
        Assert.Single(Scan("g.md", bad.Replace("```csv", "```text")));
        Assert.Empty(Scan("g.md", bad.Replace("```csv", "```powershell")));
        Assert.Empty(Scan("g.md", "```csv\nrequest_id,mrn\nR1,SYNTH0001\n```\n"));
    }

    [Fact]
    public void Uid_shapes_outside_the_two_allowed_roots_are_flagged()
    {
        Assert.Empty(Scan("g.md", "Sample 1.2.3.4.5.6.7 and transfer syntax 1.2.840.10008.1.2.1 and version 10.0.19045 and IP 10.1.2.3"));
        var v = Scan("g.md", "Study 1.3.6.1.4.1.9590.100.1.2.12345 in prose.");
        Assert.Single(v);
        Assert.DoesNotContain("9590", v[0]);
        Assert.Single(Scan("g.md", "```\nUID=2.16.840.1.113883.3.1\n```"));
    }

    [Fact]
    public void Mrn_prose_needs_a_digit_in_a_five_plus_character_value_and_SYNTH_is_allowed()
    {
        Assert.Empty(Scan("g.md", "The MRN must be letters or digits. MRN column. MRN: SYNTH0001. MRN 1234 is short."));
        Assert.Single(Scan("g.md", "Patient MRN: " + Eight + " was found."));
        Assert.Single(Scan("g.md", "MRN AB12345 here"));
        Assert.Empty(Scan("g.md", "MRN synth12345 here"));
    }

    [Fact]
    public void Mrn_prose_is_found_in_common_markdown_shapes_and_any_letter_case()
    {
        foreach (var shape in new[] { "MRN `{0}`", "| MRN | {0} |", "mrn: {0}", "Mrn {0}", "MRN #{0}", "MRN={0}" })
            Assert.Single(Scan("g.md", string.Format(shape, Eight)));
        Assert.Empty(Scan("g.md", "| MRN | SYNTH0001 |"));
    }

    [Fact]
    public void Markdown_tables_with_an_mrn_column_are_checked()
    {
        var table = "| request_id | `mrn` | reference_date |\n|---|---|---|\n| R1 | SYNTH0001 | 2025-01-15 |\n| R2 | " + Seven + " | 2025-01-16 |\n";
        Assert.Single(Scan("g.md", table));
        Assert.Empty(Scan("g.md", "| Column | Meaning |\n|---|---|\n| mrn | Letters and digits only |\n"));
        Assert.Empty(Scan("g.md", table.Replace(Seven, "<mrn>")));
    }

    [Theory]
    [InlineData("DOB: 12-Mar-1980")]
    [InlineData("DOB 12-MAR-1980")]
    [InlineData("DOB 12.Mar.1980")]
    [InlineData("DOB March 12th, 1980")]
    [InlineData("date of birth 3rd Mar 1980")]
    public void Birth_dates_with_hyphens_dots_or_ordinals_are_flagged(string text)
    {
        Assert.Single(Scan("g.md", text));
    }

    [Fact]
    public void Dates_after_a_birth_label_are_flagged()
    {
        Assert.Single(Scan("g.md", "DOB: " + IsoBirth));
        Assert.Single(Scan("g.md", "| Date of birth | " + UsBirth + " |"));
        Assert.Single(Scan("g.md", "birth date 12 Mar 1980"));
        Assert.Single(Scan("g.md", "DOB March 12, 1980"));
        Assert.Empty(Scan("g.md", "Do not include a DOB or date of birth in the comment column. Reference date 2025-01-15."));
    }

    [Fact]
    public void Html_is_stripped_of_tags_before_the_text_rules_run()
    {
        var html = "<html><body><p>Patient <b>MRN:</b> <code>" + Eight + "</code> and <span>1.3.6.1.4.1.5.6.7</span></p>"
                 + "<script>var x = '9.9.9.9.9.9.9';</script></body></html>";
        // The label, then tags, then the value: once the tags are stripped the label is followed by spaces and the value.
        var v = Scan("p.html", html);
        Assert.Equal(2, v.Count);
        Assert.Contains(v, x => x.Contains("MRN followed by a value"));
        Assert.Contains(v, x => x.Contains("UID outside"));
    }

    [Fact]
    public void Html_pre_blocks_get_the_mrn_column_check()
    {
        var html = "<pre><code class=\"language-csv\">request_id,mrn,reference_date\nR1,SYNTH0001,2025-01-15\nR2,4445556,2025-01-16\n</code></pre>";
        Assert.Single(Scan("p.html", html));
        Assert.Empty(Scan("p.html", html.Replace("4445556", "SYNTH0002")));
    }

    [Fact]
    public void Html_entities_are_decoded_and_clean_pages_pass()
    {
        Assert.Empty(Scan("p.html", "<p>&lt;placeholder&gt; Version 1.2.3 &amp; 1.2.840.10008.5.1.4.1.1.2</p>"));
        Assert.Equal("a b", PhiScan.StripHtml("<p>a</p><p>b</p>").Replace("\n", " ").Trim().Replace("  ", " "));
    }

    // ------------------------------------------------------------------------------------------ ScanText (arbitrary string)

    private static string SyntheticUid() => string.Join(".", "1", "2", "840", "113619", "2", "3", "4", "5", "6");

    [Fact]
    public void ScanText_applies_the_uid_mrn_and_birth_date_rules_to_any_string_whatever_its_name()
    {
        var uid = PhiScan.ScanText("x.attr", "id=" + SyntheticUid());
        Assert.Contains("x.attr:1: UID outside the allowed roots", Assert.Single(uid));
        Assert.DoesNotContain("113619", uid[0]);

        var mrn = PhiScan.ScanText("x.comment", "Patient MRN: " + Eight);
        Assert.Contains("MRN followed by a value", Assert.Single(mrn));
        Assert.DoesNotContain(Eight, mrn[0]);

        Assert.Contains("date of birth label", Assert.Single(PhiScan.ScanText("x.script", "var s = 'DOB: " + IsoBirth + "';")));
    }

    [Fact]
    public void ScanText_does_not_strip_tags_or_apply_the_file_type_rules_and_passes_clean_or_allowed_text()
    {
        // The text is taken as it is: no tag stripping, no extension filter, no mrn-column rule.
        Assert.Empty(PhiScan.ScanText("x.js", "var a = 'MRN: SYNTH0001'; // 1.2.3.4.5.6.7 and 1.2.840.10008.1.2.1"));
        Assert.Empty(PhiScan.ScanText("x.js", ""));
        Assert.Empty(PhiScan.ScanText("t.csv", "request_id,mrn\nR1," + Seven + "\n"));
        Assert.Single(PhiScan.ScanText("x.js", "<b>MRN:</b>MRN " + Eight));
    }

    [Fact]
    public void ScanText_and_Scan_report_the_same_text_rule_violations_for_a_markdown_file()
    {
        var text = "Study " + SyntheticUid() + "\nMRN: " + Eight + "\nDOB: " + IsoBirth + "\n";
        Assert.Equal(Scan("g.md", text), PhiScan.ScanText("g.md", text));
        Assert.Equal(3, PhiScan.ScanText("g.md", text).Count);
    }

    // ---- Excel-quoted directive before the header (spec AC7-AC9b)

    private const string QuotedDirective = "\"#MIM --modalities=MR,CT\",,\n";

    private static List<string> MrnColumnViolations(string name, string text) =>
        Scan(name, text).Where(v => v.Contains("mrn column value")).ToList();

    [Fact]
    public void An_Excel_quoted_directive_before_the_header_is_skipped_so_the_mrn_column_is_still_checked()
    {
        var body = QuotedDirective + "request_id,mrn,reference_date\nR1,SYNTH0001,2026-01-01\nR2,NOTSYNTHA,2026-01-02\n";
        var job = Assert.Single(MrnColumnViolations("a.mimjob", body));
        Assert.Contains("a.mimjob:4:", job);
        Assert.DoesNotContain("NOTSYNTHA", job);
        Assert.Single(MrnColumnViolations("t.csv", body));
        Assert.Single(MrnColumnViolations("g.md", "text\n\n```csv\n" + body + "```\n"));
        Assert.Empty(MrnColumnViolations("a.mimjob", body.Replace("NOTSYNTHA", "SYNTHB")));
    }

    // F1 (PR #8 review): a quoted first cell starting with '#' makes a line a skipped directive only when the line has no
    // mrn cell. A real header such as "#id",mrn,... is the header, so its mrn column is checked and counted.
    [Fact]
    public void A_header_whose_quoted_first_cell_starts_with_a_hash_is_still_the_header_when_it_has_an_mrn_cell()
    {
        var body = "\"#id\",mrn,reference_date\nR1,SYNTH0001,2026-01-01\nR2,NOTSYNTHA,2026-01-02\n";
        Assert.Contains("a.mimjob:3:", Assert.Single(MrnColumnViolations("a.mimjob", body)));
        Assert.Single(MrnColumnViolations("t.csv", body));
        Assert.Single(MrnColumnViolations("g.md", "text\n\n```csv\n" + body + "```\n"));
        Assert.Single(MrnColumnViolations("a.mimjob", QuotedDirective + body));
        var counts = Count(("h.mimjob", body), ("d.mimjob", QuotedDirective + body));
        Assert.Equal(1, counts["h.mimjob"]);
        Assert.Equal(1, counts["d.mimjob"]);
    }

    [Fact]
    public void A_quoted_hash_cell_that_is_not_first_does_not_stop_the_line_being_the_header()
    {
        var body = "request_id,mrn,\"#note\"\nR1,NOTSYNTHA,x\n";
        Assert.Single(MrnColumnViolations("a.mimjob", body));
        Assert.Empty(MrnColumnViolations("a.mimjob", body.Replace("NOTSYNTHA", "SYNTHB")));
    }

    [Fact]
    public void After_the_header_a_quoted_hash_value_in_the_mrn_column_is_flagged()
    {
        Assert.Single(MrnColumnViolations("a.mimjob", "request_id,mrn,reference_date\nR1,\"#NOTSYNTHA\",2026-01-01\n"));
        // The skip applies only before the header: here mrn is the first column.
        Assert.Single(MrnColumnViolations("a.mimjob", "mrn,request_id,reference_date\n\"#NOTSYNTHA\",R1,2026-01-01\n"));
    }

    // ---- CountMrnColumns (spec AC10)

    private static Dictionary<string, int> Count(params (string Name, string Text)[] files) =>
        PhiScan.CountMrnColumns(files.Select(f => new KeyValuePair<string, string>(f.Name, f.Text)));

    [Fact]
    public void CountMrnColumns_is_0_without_an_mrn_header_and_1_with_one_also_after_a_quoted_directive()
    {
        var counts = Count(
            ("none.mimjob", "request_id,reference_date\nR1,2026-01-01\n"),
            ("one.mimjob", "#!MIMJOB v1\nrequest_id,mrn\nR1,SYNTH1\n"),
            ("quoted.csv", QuotedDirective + "request_id,mrn\nR1,SYNTH1\n"),
            ("quoted.mimjob", QuotedDirective + "request_id,mrn\nR1,SYNTH1\n"),
            ("empty.csv", ""));
        Assert.Equal(0, counts["none.mimjob"]);
        Assert.Equal(1, counts["one.mimjob"]);
        Assert.Equal(1, counts["quoted.csv"]);
        Assert.Equal(1, counts["quoted.mimjob"]);
        Assert.Equal(0, counts["empty.csv"]);
    }

    [Fact]
    public void CountMrnColumns_counts_each_mrn_headed_fenced_block_of_a_markdown_file()
    {
        var md = "```csv\nrequest_id,mrn\nR1,SYNTH1\n```\n\n```text\nrequest_id,reference_date\nR1,2026-01-01\n```\n\n```\nmrn,request_id\nSYNTH2,R2\n```\n\n```python\nrequest_id,mrn\n```\n";
        Assert.Equal(2, Count(("a.md", md))["a.md"]);
    }

    [Fact]
    public void CountMrnColumns_never_counts_markdown_pipe_tables()
    {
        var md = "| request_id | mrn |\n| --- | --- |\n| R1 | <mrn> |\n";
        var counts = Count(("t.md", md));
        Assert.True(counts.ContainsKey("t.md"));
        Assert.Equal(0, counts["t.md"]);
    }

    [Fact]
    public void CountMrnColumns_counts_each_html_pre_block()
    {
        var html = "<pre>request_id,mrn\nR1,SYNTH1\n</pre><p>x</p><pre><code>mrn,request_id\nSYNTH2,R2\n</code></pre><pre>request_id\nR1\n</pre>";
        Assert.Equal(2, Count(("p.html", html))["p.html"]);
    }

    [Fact]
    public void CountMrnColumns_has_a_key_for_every_scanned_file_skips_other_names_and_sums_duplicates()
    {
        var counts = Count(
            ("a.mimjob", "request_id,mrn\nR1,SYNTH1\n"),
            ("a.mimjob", "mrn\nSYNTH2\n"),
            ("b.md", "no blocks here"),
            ("site.js", "request_id,mrn\n"),
            ("c.txt", "request_id,mrn\n"));
        Assert.Equal(2, counts["a.mimjob"]);
        Assert.Equal(0, counts["b.md"]);
        Assert.Equal(2, counts.Count);
    }

    [Fact]
    public void CountMrnColumns_does_not_throw_on_odd_content()
    {
        var counts = Count(
            ("empty.md", ""),
            ("open.md", "```csv\nrequest_id,mrn\nR1,SYNTH1\n"),
            ("open.html", "<pre>request_id,mrn\nR1,SYNTH1\n"),
            ("quote.csv", "\"unterminated,mrn\n"),
            ("blank.mimjob", "\n\n#\n"));
        Assert.Equal(1, counts["open.md"]);
        Assert.Equal(0, counts["open.html"]);
        Assert.Equal(0, counts["empty.md"]);
        Assert.Equal(0, counts["blank.mimjob"]);
        Assert.True(counts.ContainsKey("quote.csv"));
    }

    [Fact]
    public void CountMrnColumnsInFiles_names_files_relative_to_the_display_root_with_forward_slashes()
    {
        var root = Path.Combine(Path.GetTempPath(), "phiscan-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        try
        {
            var job = Path.Combine(root, "sub", "a.mimjob");
            var other = Path.Combine(root, "sub", "x.json");
            File.WriteAllText(job, "request_id,mrn\nR1,SYNTH1\n");
            File.WriteAllText(other, "mrn");
            var rel = PhiScan.CountMrnColumnsInFiles(new[] { job, other }, root);
            Assert.Equal(new[] { "sub/a.mimjob" }, rel.Keys.ToArray());
            Assert.Equal(1, rel["sub/a.mimjob"]);
            Assert.Equal(1, PhiScan.CountMrnColumnsInFiles(new[] { job })[job]);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Other_extensions_are_ignored()
    {
        Assert.Empty(Scan("site.js", "MRN: " + Eight + " DOB: " + IsoBirth + " 1.3.6.1.4.1.9.9.9"));
        Assert.False(PhiScan.IsScanned("x.css"));
        Assert.True(PhiScan.IsScanned("X.HTML"));
    }
}
