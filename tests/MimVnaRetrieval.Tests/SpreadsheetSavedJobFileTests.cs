namespace MimVnaRetrieval.Tests;

/// <summary>
/// A job file filled in and saved by Excel as CSV: Excel pads every line with commas to the widest row, and saves a cell that
/// contains a comma inside quotes. The parser must accept such a file exactly as if it had been written in a text editor.
/// </summary>
public sealed class SpreadsheetSavedJobFileTests
{
    private static ServiceOptions Options() => new()
    {
        AllowedSources = { "OSU_RAD" },
        AllowedStagingAes = { new ServiceOptions().DefaultStagingAe },
        AllowedStagingLists = { "Clinical", "Research Data" },
        AllowedDestinations = { "DEST" },
    };

    [Fact]
    public void Every_line_padded_with_trailing_commas_parses_like_the_unpadded_file()
    {
        // Widest row is the 5-column header, so Excel pads everything else to 5 fields.
        var text =
            "#!MIMJOB v1,,,,\n" +
            "# Synthetic example,,,,\n" +
            "#MIM --job-name=Pilot-A,,,,\n" +
            "#MIM --owner=o,,,,\n" +
            "#MIM --destination=DEST,,,,\n" +
            "#MIM --staging-list=Research Data,,,,\n" +
            "#MIM --modalities=MR,CT,,,\n" +   // Excel split "MR,CT" into two cells
            "#MIM --window-days=30,,,,\n" +
            "request_id,mrn,reference_date,study_description_contains,comment\n" +
            "r1,SYNTH0001,2020-01-01,,\n" +
            "r2,SYNTH0002,2020-02-01,BRAIN,first visit\n" +
            ",,,,\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        var job = r.Job!;
        Assert.Equal("Pilot-A", job.JobName);
        Assert.Equal("o", job.Owner);
        Assert.Equal("Research Data", job.StagingList);
        Assert.Equal(new[] { "MR", "CT" }, job.Modalities);
        Assert.Equal(30, job.WindowDays);
        Assert.Equal(2, job.Rows.Count);
    }

    [Fact]
    public void A_header_padded_with_empty_columns_is_accepted()
    {
        var text =
            "#!MIMJOB v1,,,,,\n#MIM --job-name=t,,,,,\n#MIM --owner=o,,,,,\n#MIM --destination=DEST,,,,,\n" +
            "#MIM --modalities=CT,,,,,\n# A comment, with, five, commas, made, a wide row\n" +
            "request_id,mrn,reference_date,,,\n" +
            "r1,SYNTH0001,2020-01-01,,,\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Single(r.Job!.Rows);
    }

    [Fact]
    public void A_data_row_padded_to_the_same_width_as_a_padded_header_is_accepted()
    {
        var text =
            "#!MIMJOB v1,,,,\n#MIM --job-name=t,,,,\n#MIM --owner=o,,,,\n#MIM --destination=DEST,,,,\n#MIM --modalities=CT,,,,\n" +
            "request_id,mrn,reference_date,,\n" +
            "r1,SYNTH0001,2020-01-01,,\n" +
            "r2,SYNTH0002,2020-01-02, , \n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Equal(2, r.Job!.Rows.Count);
    }

    [Fact]
    public void A_data_row_with_extra_non_empty_fields_is_still_an_error()
    {
        var text =
            "#!MIMJOB v1\n#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=CT\n" +
            "request_id,mrn,reference_date\n" +
            "r1,SYNTH0001,2020-01-01,oops\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("expected 3 fields, found 4"));
    }

    [Fact]
    public void A_directive_typed_into_one_cell_and_saved_with_quotes_is_unwrapped()
    {
        // Typing "#MIM --modalities=MR,CT" into a single cell makes Excel save it quoted.
        var text =
            "#!MIMJOB v1,,\n#MIM --job-name=t,,\n#MIM --owner=o,,\n#MIM --destination=DEST,,\n" +
            "\"#MIM --modalities=MR,CT\",,\n" +
            "request_id,mrn,reference_date\n" +
            "r1,SYNTH0001,2020-01-01\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Equal(new[] { "MR", "CT" }, r.Job!.Modalities);
    }

    [Fact]
    public void A_typed_row_with_one_comma_too_many_is_still_an_error_and_never_realigned()
    {
        // The user meant description "BRAIN, HEAD" and an empty comment. Dropping the trailing empty field would silently
        // turn this into description "BRAIN" and comment "HEAD", a broader filter that can pick a different study.
        var text =
            "#!MIMJOB v1\n#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=MR\n" +
            "request_id,mrn,reference_date,study_description_contains,comment\n" +
            "P01,SYNTH0001,2022-01-18,BRAIN, HEAD,\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("expected 5 fields, found 6"));
    }

    [Theory]
    // A stray trailing comma on a typed header must not let a typed row shift a value into the comment column.
    [InlineData("P01,SYNTH0001,2022-01-18,BRAIN, HEAD,")]
    [InlineData("R1,SYNTH0001,2020-01-01,,CT CHEST,")]
    public void A_header_with_a_stray_trailing_comma_does_not_realign_typed_rows(string row)
    {
        var text =
            "#!MIMJOB v1\n#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=MR\n" +
            "request_id,mrn,reference_date,study_description_contains,comment,\n" +
            row + "\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("expected 5 fields, found 6"));
    }

    [Fact]
    public void Padding_is_not_trusted_when_the_lines_before_the_header_disagree_on_width()
    {
        // Format line and directives padded to 6, but one directive was retyped by hand without padding.
        var text =
            "#!MIMJOB v1,,,,,\n#MIM --job-name=t,,,,,\n#MIM --owner=o\n#MIM --destination=DEST,,,,,\n#MIM --modalities=MR,,,,,\n" +
            "request_id,mrn,reference_date,study_description_contains,comment,\n" +
            "P01,SYNTH0001,2022-01-18,BRAIN, HEAD,\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("expected 5 fields, found 6"));
    }

    [Fact]
    public void A_uniformly_padded_file_accepts_rows_padded_to_exactly_that_width_only()
    {
        var head =
            "#!MIMJOB v1,,,,,\n#MIM --job-name=t,,,,,\n#MIM --owner=o,,,,,\n#MIM --destination=DEST,,,,,\n#MIM --modalities=MR,,,,,\n" +
            "request_id,mrn,reference_date,study_description_contains,comment,\n";

        var ok = JobFileParser.Parse(head + "P01,SYNTH0001,2022-01-18,BRAIN,,\n", Options());
        Assert.True(ok.IsValid, string.Join("; ", ok.Errors));
        Assert.Equal("BRAIN", ok.Job!.Rows[0].StudyDescriptionContains);

        var tooWide = JobFileParser.Parse(head + "P01,SYNTH0001,2022-01-18,BRAIN,,,\n", Options());
        Assert.False(tooWide.IsValid);
    }

    [Fact]
    public void A_row_wider_than_the_padded_header_is_still_an_error()
    {
        var text =
            "#!MIMJOB v1\n#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=CT\n" +
            "request_id,mrn,reference_date,\n" +
            "r1,SYNTH0001,2020-01-01,,\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("expected 3 fields, found 5"));
    }

    [Fact]
    public void A_directive_with_a_quoted_comma_value_that_excel_split_into_cells_is_rebuilt()
    {
        // Text editor: #MIM --description="a, b". Excel opens it as two cells and saves both quoted.
        var text =
            "#!MIMJOB v1,,\n#MIM --job-name=t,,\n#MIM --owner=o,,\n#MIM --destination=DEST,,\n#MIM --modalities=CT,,\n" +
            "\"#MIM --description=\"\"a\",\" b\"\"\",\n" +
            "request_id,mrn,reference_date\n" +
            "r1,SYNTH0001,2020-01-01\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Equal("a, b", r.Job!.Description);
        Assert.Single(r.Job.Rows);
    }

    [Fact]
    public void A_quoted_hash_cell_after_the_header_is_a_data_row_not_a_silent_comment()
    {
        var text =
            "#!MIMJOB v1\n#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=CT\n" +
            "request_id,mrn,reference_date\n" +
            "r1,SYNTH0001,2020-01-01\n" +
            "\"#r2,SYNTH0002,2020-01-02\"\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("expected 3 fields, found 1"));
    }

    [Theory]
    [InlineData("#MIM --job-name=A,,,,", "#MIM --job-name=A")]
    [InlineData("#!MIMJOB v1, , ,\t", "#!MIMJOB v1")]
    [InlineData("\"#MIM --modalities=MR,CT\",,", "#MIM --modalities=MR,CT")]
    [InlineData("\"# say \"\"hi\"\"\"", "# say \"hi\"")]
    [InlineData("request_id,mrn,reference_date,,", "request_id,mrn,reference_date")]
    [InlineData("\"#MIM --description=\"\"a\",\" b\"\"\",,", "#MIM --description=\"a, b\"")]
    [InlineData("\"# Owner's \"\"pilot\"\" list\", see ticket,,,", "# Owner's \"pilot\" list, see ticket")]
    [InlineData("\"a\",\"b\"", "\"a\",\"b\"")]          // two quoted cells: left alone
    [InlineData("#MIM --job-name=A", "#MIM --job-name=A")]
    public void UnpadSpreadsheetLine_removes_only_spreadsheet_artefacts(string line, string expected)
    {
        Assert.Equal(expected, JobFileParser.UnpadSpreadsheetLine(line));
    }

    [Fact]
    public void A_near_miss_directive_padded_by_excel_is_still_an_error()
    {
        var text =
            "#!MIMJOB v1,,\n#MIM --job-name=t,,\n#MIM --owner=o,,\n#MIM --destination=DEST,,\n#MIM --modalities=CT,,\n" +
            "#MIM--window-days=30,,\n" +
            "request_id,mrn,reference_date\n" +
            "r1,SYNTH0001,2020-01-01\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("directive", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void An_exclude_term_that_excel_split_at_its_comma_keeps_its_space()
    {
        // Text editor: #MIM --exclude-series="SAG, T1". Excel splits it at the comma and saves both cells quoted.
        // Losing the space would change the term to "SAG,T1" and a series described "SAG, T1" would no longer be excluded.
        var text =
            "#!MIMJOB v1,,\n#MIM --job-name=t,,\n#MIM --owner=o,,\n#MIM --destination=DEST,,\n#MIM --modalities=CT,,\n" +
            "\"#MIM --exclude-series=\"\"SAG\",\" T1\"\"\",\n" +
            "request_id,mrn,reference_date\n" +
            "r1,SYNTH0001,2020-01-01\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Contains("SAG, T1", r.Job!.ExcludeSeries);
    }

    [Fact]
    public void A_comment_whose_first_cell_excel_quoted_is_not_taken_as_the_header()
    {
        // Excel quotes only the cells that need it, so the line starts with a quote but does not end with one.
        var text =
            "#!MIMJOB v1,,\n\"# Owner's \"\"pilot\"\" list\", see ticket,\n#MIM --job-name=t,,\n#MIM --owner=o,,\n" +
            "#MIM --destination=DEST,,\n#MIM --modalities=CT,,\n" +
            "request_id,mrn,reference_date\n" +
            "r1,SYNTH0001,2020-01-01\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Single(r.Job!.Rows);
    }

    [Fact]
    public void Removing_spreadsheet_padding_from_rows_is_reported_as_a_warning()
    {
        // A row typed by hand with an unquoted comma and a trailing comma looks exactly like a padded Excel row,
        // so the parser cannot reject it; it warns instead so the submitter can check.
        var text =
            "#!MIMJOB v1,,,,,\n#MIM --job-name=t,,,,,\n#MIM --owner=o,,,,,\n#MIM --destination=DEST,,,,,\n#MIM --modalities=MR,,,,,\n" +
            "request_id,mrn,reference_date,study_description_contains,comment,\n" +
            "P01,SYNTH0001,2022-01-18,BRAIN, HEAD,\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Contains(r.Warnings, w => w.Contains("padding", StringComparison.OrdinalIgnoreCase) && w.Contains("comma"));
    }

    [Fact]
    public void A_file_without_padding_gets_no_padding_warning()
    {
        var text =
            "#!MIMJOB v1\n#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=MR\n" +
            "request_id,mrn,reference_date\n" +
            "P01,SYNTH0001,2022-01-18\n";

        var r = JobFileParser.Parse(text, Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.DoesNotContain(r.Warnings, w => w.Contains("padding", StringComparison.OrdinalIgnoreCase));
    }
}
