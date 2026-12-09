using System.Text.RegularExpressions;

namespace MimVnaRetrieval.Tests.Docs;

/// <summary>
/// The two meanings of "appears in a document" used by the doc-coverage tests. Neither is a bare substring match:
/// <list type="bullet">
/// <item><b>token</b>: the value wrapped in single backticks, such as <c>`COMPLETED`</c>. The backticks are the word
/// boundaries, so <c>`COMPLETED`</c> does not match <c>`COMPLETED_WITH_ISSUES`</c>.</item>
/// <item><b>table cell</b>: a row of a markdown table whose first cell, trimmed, is exactly the backtick-wrapped value.
/// Rows must belong to a real table (a pipe-started block whose second line is a separator row) and text inside fenced
/// code blocks is ignored.</item>
/// </list>
/// </summary>
internal static class DocText
{
    private static readonly Regex SeparatorRow = new(@"^\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$", RegexOptions.Compiled);

    /// <summary>True when <paramref name="value"/> appears wrapped in single backticks anywhere in <paramref name="markdown"/>.</summary>
    public static bool HasToken(string markdown, string value) =>
        Regex.IsMatch(markdown, "(?<!`)`" + Regex.Escape(value) + "`(?!`)");

    /// <summary>True when a table row of <paramref name="markdown"/> has <c>`value`</c> as its first cell.</summary>
    public static bool HasTableCell(string markdown, string value) => FirstCells(markdown).Contains("`" + value + "`");

    /// <summary>The values from <paramref name="values"/> that do not appear as a token, in input order.</summary>
    public static List<string> MissingTokens(string markdown, IEnumerable<string> values) =>
        values.Where(v => !HasToken(markdown, v)).ToList();

    /// <summary>The values from <paramref name="values"/> that do not appear as a table cell, in input order.</summary>
    public static List<string> MissingCells(string markdown, IEnumerable<string> values)
    {
        var cells = FirstCells(markdown);
        return values.Where(v => !cells.Contains("`" + v + "`")).ToList();
    }

    /// <summary>The trimmed first cell of every row (separator rows excluded) of every table outside fenced code blocks.</summary>
    public static HashSet<string> FirstCells(string markdown)
    {
        var cells = new HashSet<string>(StringComparer.Ordinal);
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool inFence = false;
        var block = new List<string>();

        void Flush()
        {
            if (block.Count >= 2 && SeparatorRow.IsMatch(block[1].Trim()))
            {
                for (int i = 0; i < block.Count; i++)
                {
                    if (i == 1) continue;
                    var first = FirstCell(block[i]);
                    if (first is not null) cells.Add(first);
                }
            }
            block.Clear();
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("```") || line.StartsWith("~~~"))
            {
                Flush();
                inFence = !inFence;
                continue;
            }
            if (inFence) continue;
            if (line.StartsWith('|')) block.Add(line);
            else Flush();
        }
        Flush();
        return cells;
    }

    // First cell: text between the leading '|' and the next unescaped '|'.
    private static string? FirstCell(string row)
    {
        int i = 1;
        while (i < row.Length)
        {
            if (row[i] == '|' && row[i - 1] != (char)92) break; // 92 is the backslash
            i++;
        }
        return i >= row.Length ? null : row.Substring(1, i - 1).Trim();
    }
}
