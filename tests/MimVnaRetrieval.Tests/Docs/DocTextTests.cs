using MimVnaRetrieval.Tests.Docs;

namespace MimVnaRetrieval.Tests.Docs;

/// <summary>Unit tests of the two meanings of "appears" in <see cref="DocText"/>.</summary>
public class DocTextTests
{
    private const string Table = """
        | Status | Meaning |
        |---|---|
        | `COMPLETED_WITH_ISSUES` | Finished, with problems. |
        | `PENDING` | Waiting, see `COMPLETED`. |
        """;

    [Fact]
    public void Token_COMPLETED_does_not_match_COMPLETED_WITH_ISSUES()
    {
        Assert.False(DocText.HasToken("The status is `COMPLETED_WITH_ISSUES` here.", "COMPLETED"));
        Assert.True(DocText.HasToken("The status is `COMPLETED_WITH_ISSUES` here.", "COMPLETED_WITH_ISSUES"));
        Assert.True(DocText.HasToken("The status is `COMPLETED` here.", "COMPLETED"));
    }

    [Fact]
    public void Token_needs_backticks_and_is_not_a_substring()
    {
        Assert.False(DocText.HasToken("COMPLETED without backticks", "COMPLETED"));
        Assert.False(DocText.HasToken("a `x COMPLETED y` span", "COMPLETED"));
        Assert.False(DocText.HasToken("a ``COMPLETED`` double-backtick span", "COMPLETED"));
        Assert.True(DocText.HasToken("a `Service:InboxPath` and `-h`", "-h"));
        Assert.True(DocText.HasToken("`a.b` literal dot", "a.b"));
        Assert.False(DocText.HasToken("`axb`", "a.b"));
    }

    [Fact]
    public void Cell_COMPLETED_does_not_match_COMPLETED_WITH_ISSUES_row()
    {
        Assert.True(DocText.HasTableCell(Table, "COMPLETED_WITH_ISSUES"));
        Assert.False(DocText.HasTableCell(Table, "COMPLETED"));
    }

    [Fact]
    public void Cell_must_be_the_first_cell_not_a_later_one_or_prose()
    {
        // COMPLETED appears in the second cell of the PENDING row, but only as a token, not as a first cell.
        Assert.True(DocText.HasToken(Table, "COMPLETED"));
        Assert.False(DocText.HasTableCell(Table, "COMPLETED"));
        Assert.False(DocText.HasTableCell("Prose with `PENDING` in it.", "PENDING"));
        Assert.True(DocText.HasTableCell(Table, "PENDING"));
    }

    [Fact]
    public void Cell_ignores_whitespace_around_the_cell_and_requires_the_backticks()
    {
        Assert.True(DocText.HasTableCell("| h |\n|---|\n|   `X`   | y |", "X"));
        Assert.False(DocText.HasTableCell("| h |\n|---|\n| X | y |", "X"));
        Assert.False(DocText.HasTableCell("| h |\n|---|\n| `X` and more | y |", "X"));
    }

    [Fact]
    public void Cell_ignores_pipe_lines_that_are_not_a_table_and_tables_inside_code_fences()
    {
        Assert.False(DocText.HasTableCell("| `X` | stray pipe line, no separator row", "X"));
        Assert.False(DocText.HasTableCell("```\n| h |\n|---|\n| `X` |\n```", "X"));
    }

    [Fact]
    public void Cell_works_with_CRLF_and_a_table_without_outer_pipes_on_the_separator()
    {
        Assert.True(DocText.HasTableCell("| h | i |\r\n|---|---|\r\n| `X` | y |\r\n", "X"));
        Assert.True(DocText.HasTableCell("| h | i |\n| :--- | ---: |\n| `Y` | y |", "Y"));
    }

    [Fact]
    public void Missing_helpers_list_what_is_absent_in_input_order()
    {
        Assert.Equal(new[] { "COMPLETED", "ZED" }, DocText.MissingCells(Table, new[] { "PENDING", "COMPLETED", "ZED" }));
        Assert.Equal(new[] { "ZED" }, DocText.MissingTokens(Table, new[] { "PENDING", "COMPLETED", "ZED" }));
    }
}
