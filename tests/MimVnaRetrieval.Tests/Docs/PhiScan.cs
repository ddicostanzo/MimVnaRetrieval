using System.Net;
using System.Text.RegularExpressions;

namespace MimVnaRetrieval.Tests.Docs;

/// <summary>
/// PHI scan for documentation sources and generated pages (doc-coverage test 9). Self-contained on purpose (standard
/// libraries only, no dependency on other test files) so that it can be compile-linked into another test project.
/// <para>Rules, applied to a set of (name, text) files:</para>
/// <list type="number">
/// <item><b>mrn column:</b> in <c>.mimjob</c> and <c>.csv</c> files, in fenced <c>csv</c>/<c>text</c> (also <c>txt</c>,
/// <c>mimjob</c> and unlabelled) blocks of markdown, and in <c>&lt;pre&gt;</c> blocks of HTML, the header line is the
/// first line, other than an unquoted <c>#</c> comment or <c>#MIM</c> directive, that has a cell named <c>mrn</c>. Every
/// line before it is skipped: prose, an Excel-quoted directive such as <c>"#MIM --modalities=MR,CT",,</c>, or a table
/// without an mrn column. Only the first such line is the header (a later line with an <c>mrn</c> cell is data). After
/// the header, only unquoted leading-<c>#</c> lines are skipped, so a quoted <c>"#..."</c> value in the mrn column is
/// checked. Every later row's value in that column must start with <c>SYNTH</c>
/// (any letter case) or be a template <c>&lt;placeholder&gt;</c>. <see cref="CountMrnColumns"/> counts the blocks that
/// have such a header, so a test can show that the scan is not vacuous.</item>
/// <item><b>UID shape:</b> in all text, <c>\b\d+(\.\d+){5,}\b</c> must start with <c>1.2.3.4.5.</c> (sample root) or
/// <c>1.2.840.10008.</c> (DICOM standard).</item>
/// <item><b>MRN prose:</b> in all text, <c>MRN</c> (any letter case) followed by separators (colon, space, <c>#</c>, <c>=</c>,
/// <c>|</c> or a backtick) and a 5+ character value that contains a digit is a violation unless the value starts with <c>SYNTH</c>.</item>
/// <item><b>mrn column in markdown tables:</b> in a pipe table whose header has an <c>mrn</c> cell, a value in that column that
/// contains a digit must start with <c>SYNTH</c> or be a <c>&lt;placeholder&gt;</c>.</item>
/// <item><b>Birth dates:</b> a DOB, date of birth or birth date label followed (nearby, same line) by a date.</item>
/// </list>
/// Violations are reported as <c>name:line: rule (masked value)</c>. The value is masked to its first two characters so
/// that the report itself does not repeat a possible identifier.
/// </summary>
internal static class PhiScan
{
    private static readonly Regex UidShape = new(@"\b\d+(\.\d+){5,}\b", RegexOptions.Compiled);
    private static readonly Regex MrnProse = new(@"\bMRN\b[:\s#=|`]+(?=[A-Za-z0-9]*\d)(?<v>[A-Za-z0-9]{5,})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Placeholder = new(@"^<[^<>]+>$", RegexOptions.Compiled);

    private const string DatePattern =
        @"(?:\d{4}[-/.]\d{1,2}[-/.]\d{1,2}|\d{1,2}[-/.]\d{1,2}[-/.]\d{2,4}|\d{8}|\d{1,2}(?:st|nd|rd|th)?[ .-](?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\.?[ ,.-]*\d{2,4}|(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\.? \d{1,2}(?:st|nd|rd|th)?,? \d{2,4})";

    private static readonly Regex BirthDate = new(
        @"(?:\bDOB\b|date[\s-]+of[\s-]+birth|birth[\s-]*date)[^\n]{0,30}?(?<![\w.])(?<v>" + DatePattern + @")(?![\w])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Fence = new(@"^\s{0,3}(```|~~~)\s*(?<lang>[A-Za-z0-9_+-]*)", RegexOptions.Compiled);
    private static readonly Regex PreBlock = new(@"<pre\b[^>]*>(?<c>.*?)</pre>", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex Tags = new(@"<[^>]*>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex ScriptOrStyle = new(@"<(script|style)\b.*?</\1\s*>", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> BlockLanguages = new(StringComparer.OrdinalIgnoreCase) { "", "csv", "text", "txt", "mimjob" };

    /// <summary>File extensions that <see cref="Scan"/> reads: markdown, job files, CSV and generated HTML.</summary>
    public static readonly string[] ScannedExtensions = { ".md", ".mimjob", ".csv", ".html", ".htm" };

    /// <summary>True when <paramref name="name"/> has an extension that <see cref="Scan"/> reads.</summary>
    public static bool IsScanned(string name) =>
        ScannedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Scans files already in memory.
    /// </summary>
    /// <param name="files">Pairs of display name (used for the extension and in the report) and the file text. Names with
    /// another extension than <see cref="ScannedExtensions"/> are ignored.</param>
    /// <returns>One line per violation; empty when the files are clean.</returns>
    public static List<string> Scan(IEnumerable<KeyValuePair<string, string>> files)
    {
        var violations = new List<string>();
        foreach (var (name, raw) in files)
        {
            if (!IsScanned(name)) continue;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            bool html = ext is ".html" or ".htm";

            // The text the all-text rules run over: markdown and plain files as they are, HTML without its tags.
            var text = html ? StripHtml(raw) : raw;
            ScanAllText(name, text, violations);

            foreach (var (lines, firstLine) in MrnBlocks(ext, raw, text))
                ScanMrnColumn(name, lines, firstLine, violations);

            // Table scanning runs for every file type, not only markdown: a pipe table can appear in any text.
            ScanMarkdownTables(name, text, violations);
        }
        return violations;
    }

    /// <summary>
    /// Reads files from disk and scans them.
    /// </summary>
    /// <param name="paths">Files to read. Files with another extension than <see cref="ScannedExtensions"/> are ignored.</param>
    /// <param name="displayRoot">When given, names in the report are paths relative to this folder.</param>
    /// <returns>One line per violation; empty when the files are clean.</returns>
    public static List<string> ScanFiles(IEnumerable<string> paths, string? displayRoot = null) =>
        Scan(paths.Where(IsScanned).Select(p => new KeyValuePair<string, string>(
            displayRoot is null ? p : Path.GetRelativePath(displayRoot, p).Replace('\\', '/'), File.ReadAllText(p))));

    /// <summary>
    /// Counts, per file, the blocks that <see cref="Scan"/> checks for an mrn column and whose header has one. It uses the
    /// same file selection, block extraction and header rule as <see cref="Scan"/>, so a test can assert that a scan of the
    /// documentation really looks at mrn columns and has not gone vacuous. Markdown pipe tables are not counted.
    /// </summary>
    /// <param name="files">Pairs of display name and file text. Names with another extension than
    /// <see cref="ScannedExtensions"/> are left out.</param>
    /// <returns>Display name to the number of mrn-headed blocks; every scanned name has a key (0 when it has none) and the
    /// counts of duplicate names are summed. Content never makes it throw.</returns>
    public static Dictionary<string, int> CountMrnColumns(IEnumerable<KeyValuePair<string, string>> files)
    {
        var counts = new Dictionary<string, int>();
        foreach (var (name, raw) in files)
        {
            if (!IsScanned(name)) continue;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            var text = ext is ".html" or ".htm" ? StripHtml(raw) : raw;
            int n = MrnBlocks(ext, raw, text).Count(b => FindMrnHeader(b.Lines) is not null);
            counts[name] = counts.GetValueOrDefault(name) + n;
        }
        return counts;
    }

    /// <summary>Reads files from disk and counts their mrn-headed blocks; see <see cref="CountMrnColumns"/>.</summary>
    /// <param name="paths">Files to read. Files with another extension than <see cref="ScannedExtensions"/> are ignored.</param>
    /// <param name="displayRoot">When given, names are paths relative to this folder, with <c>/</c> separators.</param>
    /// <returns>Display name to the number of mrn-headed blocks.</returns>
    public static Dictionary<string, int> CountMrnColumnsInFiles(IEnumerable<string> paths, string? displayRoot = null) =>
        CountMrnColumns(paths.Where(IsScanned).Select(p => new KeyValuePair<string, string>(
            displayRoot is null ? p : Path.GetRelativePath(displayRoot, p).Replace('\\', '/'), File.ReadAllText(p))));

    /// <summary>
    /// Turns an HTML page into the text a reader sees: script and style elements are dropped, other tags removed (a tag
    /// becomes a space so adjacent cells do not run together, but line breaks inside <c>&lt;pre&gt;</c> are kept) and
    /// entities decoded.
    /// </summary>
    /// <param name="html">The page source.</param>
    /// <returns>The visible text.</returns>
    public static string StripHtml(string html)
    {
        var noScript = ScriptOrStyle.Replace(html, " ");
        var noTags = Tags.Replace(noScript, m => m.Value.StartsWith("<br", StringComparison.OrdinalIgnoreCase) || IsBlockEnd(m.Value) ? "\n" : " ");
        return WebUtility.HtmlDecode(noTags);
    }

    private static bool IsBlockEnd(string tag) =>
        Regex.IsMatch(tag, @"^</(p|div|li|tr|h[1-6]|pre|table|ul|ol|blockquote)\s*>$", RegexOptions.IgnoreCase);

    // ------------------------------------------------------------------------------------------ all-text rules

    /// <summary>
    /// Applies the all-text rules (UID shape, MRN prose, birth dates) to one string. The text is taken as it is: tags are
    /// not stripped, the name's extension is not checked, and the file-type rules (mrn column, tables) do not run. Meant
    /// for text that <see cref="Scan"/> does not see, such as the attribute values, comments and scripts of a built page.
    /// </summary>
    /// <param name="name">Display name used in the report.</param>
    /// <param name="text">The text to scan.</param>
    /// <returns>One line per violation, in the same form as <see cref="Scan"/>; empty when the text is clean.</returns>
    public static List<string> ScanText(string name, string text)
    {
        var violations = new List<string>();
        ScanAllText(name, text, violations);
        return violations;
    }

    private static void ScanAllText(string name, string text, List<string> violations)
    {
        foreach (Match m in UidShape.Matches(text))
        {
            if (m.Value.StartsWith("1.2.3.4.5.", StringComparison.Ordinal) || m.Value.StartsWith("1.2.840.10008.", StringComparison.Ordinal))
                continue;
            violations.Add($"{name}:{LineOf(text, m.Index)}: UID outside the allowed roots ({Mask(m.Value)})");
        }
        foreach (Match m in MrnProse.Matches(text))
        {
            var v = m.Groups["v"].Value;
            if (v.StartsWith("SYNTH", StringComparison.OrdinalIgnoreCase)) continue;
            violations.Add($"{name}:{LineOf(text, m.Groups["v"].Index)}: MRN followed by a value ({Mask(v)})");
        }
        foreach (Match m in BirthDate.Matches(text))
            violations.Add($"{name}:{LineOf(text, m.Index)}: date of birth label followed by a date ({Mask(m.Groups["v"].Value)})");
    }

    // ------------------------------------------------------------------------------------------ mrn column

    // The blocks of one file that the mrn column rule applies to, as (lines, number of the first line): the whole file for
    // job and csv files, each <pre> block for HTML, each fenced block in a BlockLanguages language for markdown.
    private static IEnumerable<(string[] Lines, int FirstLine)> MrnBlocks(string ext, string raw, string text)
    {
        if (ext is ".mimjob" or ".csv")
        {
            yield return (SplitLines(text), 1);
        }
        else if (ext is ".html" or ".htm")
        {
            foreach (Match m in PreBlock.Matches(raw))
                yield return (SplitLines(StripHtml(m.Groups["c"].Value)), LineOf(raw, m.Groups["c"].Index));
        }
        else
        {
            var lines = SplitLines(text);
            for (int i = 0; i < lines.Length; i++)
            {
                var open = Fence.Match(lines[i]);
                if (!open.Success) continue;
                var marker = open.Groups[1].Value;
                var lang = open.Groups["lang"].Value;
                int j = i + 1;
                while (j < lines.Length && !lines[j].TrimStart().StartsWith(marker)) j++;
                if (BlockLanguages.Contains(lang))
                    yield return (lines.Skip(i + 1).Take(j - i - 1).ToArray(), i + 2);
                i = j;
            }
        }
    }

    private static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    // Pipe tables: a header row with an "mrn" cell (backticks ignored) starts a table; the separator row is skipped and the
    // table ends at the first line that does not start with '|'. Values without a digit (prose such as "Letters and digits") pass.
    private static void ScanMarkdownTables(string name, string text, List<string> violations)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int col = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (!line.StartsWith('|')) { col = -1; continue; }
            var cells = line.Trim('|').Split('|').Select(c => c.Trim().Trim('`').Trim()).ToList();
            int idx = cells.FindIndex(c => string.Equals(c, "mrn", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) { col = idx; continue; }
            if (col < 0 || col >= cells.Count) continue;
            var v = cells[col];
            if (!v.Any(char.IsDigit) || v.StartsWith("SYNTH", StringComparison.OrdinalIgnoreCase) || Placeholder.IsMatch(v)) continue;
            violations.Add($"{name}:{i + 1}: mrn column value is not SYNTH or a placeholder ({Mask(v)})");
        }
    }

    // The one header-finding routine, shared by ScanMrnColumn and CountMrnColumns. The header is the first line, other than
    // an unquoted '#' comment or '#MIM' directive, that has a cell named "mrn" (#12, user decision). Every line before it
    // is skipped, so a block that opens with prose, an Excel-quoted directive ("#MIM --modalities=MR,CT",,) or a table
    // without an mrn column still has its mrn column checked. A quoted first cell starting with '#' does not stop a line
    // with an mrn cell being the header (review F1). Only the first such line is the header: a later line with an "mrn"
    // cell is data. Returns the header's line index and the mrn cell's index, or null when no line has an mrn cell.
    private static (int Line, int Column)? FindMrnHeader(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int col = SplitCsvLine(line).FindIndex(c => string.Equals(c, "mrn", StringComparison.OrdinalIgnoreCase));
            if (col >= 0) return (i, col);
        }
        return null;
    }

    // After the header, only unquoted leading-'#' lines are skipped; a quoted "#..." value in the mrn column is checked.
    private static void ScanMrnColumn(string name, string[] lines, int firstLineNumber, List<string> violations)
    {
        if (FindMrnHeader(lines) is not var (headerLine, col)) return;
        for (int i = headerLine + 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var cells = SplitCsvLine(line);
            if (col >= cells.Count) continue;
            var v = cells[col];
            if (v.StartsWith("SYNTH", StringComparison.OrdinalIgnoreCase) || Placeholder.IsMatch(v)) continue;
            violations.Add($"{name}:{firstLineNumber + i}: mrn column value is not SYNTH or a placeholder ({Mask(v)})");
        }
    }

    // Splits one CSV line; quotes group fields and "" inside quotes is a quote. Every field is trimmed.
    private static List<string> SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"' && sb.ToString().Trim().Length == 0) { sb.Clear(); quoted = true; }
            else if (c == ',') { fields.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString().Trim());
        return fields;
    }

    private static int LineOf(string text, int index)
    {
        int line = 1;
        for (int i = 0; i < index && i < text.Length; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    private static string Mask(string value) => value.Length <= 2 ? "**" : value[..2] + new string('*', Math.Min(value.Length - 2, 6));
}
