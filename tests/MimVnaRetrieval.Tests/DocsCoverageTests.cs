using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using MimVnaRetrieval.Tests.Docs;
using MimVnaRetrieval.Tests.XmlDocs;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// Doc-coverage tests 1-10 (spec "Doc-coverage tests"). Each one fails with a list of what is missing. "Appears" means
/// a backtick token or a first table cell, see <see cref="DocText"/>; never a bare substring. Where a set is scanned
/// from source, it is compared with a hard-coded expected list so that a new literal (or a scan that stopped finding
/// one) fails the test instead of passing silently.
/// </summary>
public class DocsCoverageTests
{
    private static readonly string Root = XmlDocCoverage.FindRepoRoot();
    private static string Guide(string name) => File.ReadAllText(Path.Combine(Root, "docs", "guide", name));
    private static string Src(string name) => File.ReadAllText(Path.Combine(Root, "src", "MimVnaRetrieval", name));

    private static void NoneMissing(string what, string doc, IEnumerable<string> missing)
    {
        var list = missing.ToList();
        Assert.True(list.Count == 0, $"{what} missing from {doc} ({list.Count}):{Environment.NewLine}  " + string.Join(Environment.NewLine + "  ", list));
    }

    private static void SameSet(string what, IEnumerable<string> expected, IEnumerable<string> scanned)
    {
        var e = expected.ToList();
        var s = scanned.Distinct().ToList();
        var extra = s.Except(e).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var gone = e.Except(s).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(extra.Count == 0 && gone.Count == 0,
            $"{what}: " +
            (extra.Count > 0 ? $"found in the source but not in the expected list: {string.Join(", ", extra)}. Add it to the docs and to the expected list. " : "") +
            (gone.Count > 0 ? $"in the expected list but not found in the source: {string.Join(", ", gone)}. Remove it from the list and the docs, or fix the scan." : ""));
    }

    private static IEnumerable<string> ConstValues(Type t) =>
        t.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

    // Removes // comments and /* */ comments that are outside string literals, so a scan only sees code.
    internal static string StripComments(string code)
    {
        var sb = new StringBuilder(code.Length);
        bool str = false, verbatim = false;
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            if (str)
            {
                sb.Append(c);
                if (verbatim) { if (c == '"') { if (i + 1 < code.Length && code[i + 1] == '"') { sb.Append('"'); i++; } else str = false; } }
                else if (c == '\\' && i + 1 < code.Length) { sb.Append(code[++i]); }
                else if (c == '"') str = false;
                continue;
            }
            if (c == '/' && i + 1 < code.Length && code[i + 1] == '/')
            {
                while (i < code.Length && code[i] != '\n') i++;
                if (i < code.Length) sb.Append('\n');
                continue;
            }
            if (c == '/' && i + 1 < code.Length && code[i + 1] == '*')
            {
                int end = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? code.Length : end + 1;
                continue;
            }
            if (c == '"')
            {
                str = true;
                verbatim = (i > 0 && code[i - 1] == '@') || (i > 1 && code[i - 1] == '$' && code[i - 2] == '@');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string CodeOf(string srcFile) => StripComments(Src(srcFile));

    // ------------------------------------------------------------------------------------------------- 1

    [Fact]
    public void Test1_every_settable_option_is_a_Section_Key_table_cell_in_the_operator_guide()
    {
        var sections = new (Type Type, string Section)[] { (typeof(ServiceOptions), "Service"), (typeof(MimApiOptions), "MimApi") };

        // A new options class in Options.cs must be added to the table above (and so to the guide).
        var declared = Regex.Matches(CodeOf("Options.cs"), @"\bclass\s+(\w+)").Select(m => m.Groups[1].Value).OrderBy(x => x).ToList();
        Assert.Equal(sections.Select(s => s.Type.Name).OrderBy(x => x).ToList(), declared);

        var keys = sections.SelectMany(s => s.Type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(p => p.SetMethod is { IsPublic: true })
            .Select(p => $"{s.Section}:{p.Name}")).ToList();
        Assert.True(keys.Count >= 35, "expected the 35 settings known when this test was written, found " + keys.Count);

        NoneMissing("settings (Section:Key table cells)", "docs/guide/operator-guide.md",
            DocText.MissingCells(Guide("operator-guide.md"), keys));
    }

    // ------------------------------------------------------------------------------------------------- 2

    [Fact]
    public void Test2_job_and_request_statuses_are_table_cells_in_results_and_transfer_statuses_in_process()
    {
        // A broken scan must not pass by comparing nothing: each set is non-empty before it is compared.
        var jobStatuses = ConstValues(typeof(JobStatus)).ToList();
        var requestStatuses = ConstValues(typeof(RequestStatus)).ToList();
        var transferStatuses = ConstValues(typeof(TransferStatus)).ToList();
        Assert.True(jobStatuses.Count > 0, "No JobStatus constants were found by the scan.");
        Assert.True(requestStatuses.Count > 0, "No RequestStatus constants were found by the scan.");
        Assert.True(transferStatuses.Count > 0, "No TransferStatus constants were found by the scan.");

        var results = Guide("results.md");
        NoneMissing("JobStatus values", "docs/guide/results.md", DocText.MissingCells(results, jobStatuses));
        NoneMissing("RequestStatus values", "docs/guide/results.md", DocText.MissingCells(results, requestStatuses));
        NoneMissing("TransferStatus values", "docs/guide/process.md", DocText.MissingCells(Guide("process.md"), transferStatuses));
    }

    // ------------------------------------------------------------------------------------------------- 3

    private static readonly string[] ExpectedReasonCodes =
    {
        "NO_STUDY_DATE", "MISSING_PATIENT_ID", "PATIENT_ID_MISMATCH", "EXCLUDED_SERIES_DESCRIPTION", "STUDY_DESCRIPTION_FILTER",
        "HELD_PATIENT_ID_MISMATCH", "REVIEW_NO_STUDY_UID", "REVIEW_MULTIPLE_STUDIES", "NOT_CLOSEST_STUDY", "SELECTED"
    };

    [Fact]
    public void Test3_reason_codes_scanned_from_SelectionEngine_match_the_expected_list_and_are_table_cells_in_results()
    {
        // Every upper-case code written as a string literal in the (comment-free) source.
        var scanned = Regex.Matches(CodeOf("SelectionEngine.cs"), "\"(?<c>[A-Z][A-Z0-9_]+)\"").Select(m => m.Groups["c"].Value);
        SameSet("SelectionEngine reason codes", ExpectedReasonCodes, scanned);
        NoneMissing("reason codes", "docs/guide/results.md", DocText.MissingCells(Guide("results.md"), ExpectedReasonCodes));
    }

    // ------------------------------------------------------------------------------------------------- 4

    private static readonly string[] ExpectedAuditEvents =
    {
        "JOB_ACCEPTED", "JOB_WARNING", "MIM_JOB_ID_CONFLICT", "JOB_CANCELLED", "TRANSFER_FAILED", "TRANSFER_STALLED", "COPY_SERIES_UNLISTED", "RECONCILED",
        "REVIEW_RELEASED", "RESUBMIT", "TRANSFER_REJECTED", "SUBMIT_UNCERTAIN", "CANCEL_REQUESTED", "JOB_COMPLETED", "JOB_COMPLETED_WITH_ISSUES"
    };

    [Fact]
    public void Test4_audit_events_scanned_from_source_match_the_expected_list_and_are_table_cells_in_security()
    {
        var code = Directory.GetFiles(Path.Combine(Root, "src", "MimVnaRetrieval"), "*.cs").Select(f => StripComments(File.ReadAllText(f))).ToList();
        // The guarded operator release is implemented in SQL and writes its own audit row.
        code.AddRange(Directory.GetFiles(Path.Combine(Root, "sql"), "*.sql").Select(File.ReadAllText));
        var scanned = new List<string>();

        // (a) literals passed as the event type (third argument) of AuditAsync
        foreach (var c in code)
            scanned.AddRange(Regex.Matches(c, @"\bAuditAsync\(\s*[^,()]+,\s*[^,()]+,\s*""(?<e>[A-Z][A-Z0-9_]*)""(?=\s*[,)])").Select(m => m.Groups["e"].Value));

        // (b) 'X' values in the VALUES list of INSERT INTO mvr.AuditEvent SQL
        foreach (var c in code)
            foreach (Match insert in Regex.Matches(c, @"INSERT INTO mvr\.AuditEvent[^)]*\)\s*VALUES\s*\((?<v>[^)]*)\)", RegexOptions.IgnoreCase))
                scanned.AddRange(Regex.Matches(insert.Groups["v"].Value, @"'(?<e>[A-Z][A-Z0-9_]+)'").Select(m => m.Groups["e"].Value));

        // (c) "JOB_" + terminal JobStatus, as CloseJobsAsync builds it. VALIDATED and RUNNING are not terminal.
        Assert.Contains("\"JOB_\" + status", CodeOf("Orchestrator.cs"));
        scanned.AddRange(ConstValues(typeof(JobStatus)).Where(s => s is not ("VALIDATED" or "RUNNING")).Select(s => "JOB_" + s));

        SameSet("audit events", ExpectedAuditEvents, scanned);
        NoneMissing("audit events", "docs/guide/security.md", DocText.MissingCells(Guide("security.md"), ExpectedAuditEvents));
    }

    // ------------------------------------------------------------------------------------------------- 5

    [Fact]
    public void Test5_cli_commands_appear_as_tokens_in_the_operator_guide()
    {
        var field = typeof(Cli).GetField("Commands", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(field is not null, "Cli.Commands (private static) was not found by reflection.");
        var commands = ((string[])field!.GetValue(null)!).ToList();
        Assert.True(commands.Count >= 8, "Cli.Commands is unexpectedly short: " + string.Join(", ", commands));

        var help = new[] { "help", "--help", "-h" };
        var guide = Guide("operator-guide.md");
        var missing = commands.Where(c => !help.Contains(c)).Where(c => !DocText.HasToken(guide, c)).ToList();
        // help, --help and -h are one entry: any of them in the guide covers all three.
        if (commands.Any(help.Contains) && !help.Any(h => DocText.HasToken(guide, h))) missing.Add("help / --help / -h (any one)");
        NoneMissing("CLI commands (backtick tokens)", "docs/guide/operator-guide.md", missing);
    }

    // ------------------------------------------------------------------------------------------------- 6

    [Fact]
    public void Test6_known_directives_are_table_cells_in_the_submitter_guide()
    {
        var field = typeof(JobFileParser).GetField("KnownDirectives", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(field is not null, "JobFileParser.KnownDirectives (private static) was not found by reflection.");
        var names = ((IEnumerable<string>)field!.GetValue(null)!).ToList();
        Assert.True(names.Count >= 15, "KnownDirectives is unexpectedly short: " + string.Join(", ", names));

        NoneMissing("directives (--name table cells)", "docs/guide/submitter-guide.md",
            DocText.MissingCells(Guide("submitter-guide.md"), names.Select(n => "--" + n)));
    }

    // ------------------------------------------------------------------------------------------------- 7

    [Fact]
    public void Test7_result_columns_from_the_two_ResultWriter_headers_are_table_cells_in_results()
    {
        var src = CodeOf("ResultWriter.cs"); // comments stripped: a commented-out header literal must not be matched
        var requests = Regex.Match(src, "\"(request_id,line,[a-z_,]+)\"");
        var series = Regex.Match(src, "\"(request_id,study_date,[a-z_,]+)\"");
        Assert.True(requests.Success, "The requests.csv header literal (request_id,line,...) was not found in ResultWriter.cs.");
        Assert.True(series.Success, "The series.csv header literal (request_id,study_date,...) was not found in ResultWriter.cs.");

        var columns = requests.Groups[1].Value.Split(',').Concat(series.Groups[1].Value.Split(',')).Distinct().ToList();
        Assert.True(columns.Count >= 15, "unexpectedly few columns: " + string.Join(", ", columns));
        NoneMissing("result columns", "docs/guide/results.md", DocText.MissingCells(Guide("results.md"), columns));
    }

    // ------------------------------------------------------------------------------------------------- 8

    // One rejection message fragment as written in faq.md: the parts are the backtick texts of one table cell, in order,
    // with the changing values between them left out. FromSource entries are IntakeWorker literals that no seam reaches
    // without SQL; they are located in IntakeWorker.cs instead of being produced by the corpus.
    private sealed record Fragment(bool FromSource, params string[] Parts);

    private static readonly Fragment[] Fragments =
    {
        // Decode
        new(false, "The file is larger than", "MB."),
        new(false, "The file is saved as UTF-16 (Unicode). Save it as 'CSV UTF-8' or UTF-8 text and submit it again."),
        new(false, "The file is not valid UTF-8 (it looks like ANSI/Windows-1252). Save it as 'CSV UTF-8' or UTF-8 text and submit it again."),
        // Structure
        new(false, "the first non-blank line must be '#!MIMJOB v1'."),
        new(false, "File is empty or missing the '#!MIMJOB v1' line."),
        new(false, "No data section found. Add a CSV header line after the #MIM directives."),
        new(false, "The data section contains no valid rows."),
        new(false, "The job has", "rows; the limit is", "Split it into smaller jobs."),
        // Directives
        new(false, "#MIM directives must appear before the CSV header."),
        new(false, "looks like a directive but is not written '#MIM --key=value' (one space after #MIM)."),
        new(false, "directives must look like '#MIM --key=value'."),
        new(false, "unknown directive"),
        new(false, "appears more than once"),
        new(false, "Missing required directive"),
        new(false, "--job-name may contain only letters, digits, '.', '_' and '-' (max 64)."),
        new(false, "--owner is longer than 128 characters."),
        new(false, "--description is longer than 512 characters."),
        new(false, "--protocol is longer than 64 characters."),
        new(false, "is not on this server's allow-list"),
        new(false, "no allowed values are configured on this server"),
        new(false, "--destination must be different from the staging list."),
        new(false, "--final-op must be COPY or MOVE."),
        new(false, "--final-op=MOVE is disabled on this server (it deletes the series from the staging list)."),
        new(false, "--final-op=MOVE is never allowed from the clinical list"),
        new(false, "--window-days must be a whole number from 0 to"),
        new(false, "--modalities:", "is not a DICOM modality code."),
        new(false, "--exclude-series:", "is longer than 64 characters."),
        new(false, "--selection must be one of"),
        new(false, "--on-row-error must be 'reject' or 'skip'."),
        new(false, "--max-concurrent must be a whole number of at least 1."),
        // Locations (LocationResolver.Resolve)
        new(false, "location named", "is available to MIM Assistant."),
        new(false, "locations (", "use the uniqueId instead."),
        // Header and rows
        new(false, "duplicate column(s):"),
        new(false, "required column", "is missing."),
        new(false, "unknown column", "Allowed:"),
        new(false, "expected", "fields, found"),
        new(false, "unterminated quoted field (values may not span lines)"),
        new(false, "request_id", "must be 1-64 letters, digits, '.', '_' or '-'"),
        new(false, "request_id", "is duplicated"),
        new(false, "mrn must be 1-32 letters/digits (check for spreadsheet formatting such as 9.07953E+08)"),
        new(false, "reference_date", "must be yyyy-MM-dd"),
        new(false, "reference_date is in the future"),
        new(false, "is before 1900-01-01; check for a typo"),
        new(false, "study_description_contains is longer than 128 characters"),
        new(false, "comment is longer than 256 characters"),
        // Warnings
        new(false, "Skipped"),
        new(false, "contains '#'. Inline comments are not supported; the text is used as part of the term."),
        new(false, "exceeds the server limit;", "will be used."),
        // IntakeWorker literals (located in the source, not produced by the corpus)
        new(true, "Internal error while processing this file"),
        new(true, "An identical file was already submitted as job", "Change the file (e.g. --job-name) to run it again."),
    };

    private static string CorpusDir => Path.Combine(AppContext.BaseDirectory, "DocsCorpus");

    // Corpus text files may contain {repeat:c:n}, expanded to n copies of the text c, so long values need no long lines.
    private static string Expand(string text) =>
        Regex.Replace(text, @"\{repeat:(?<c>[^:}]+):(?<n>\d+)\}", m => string.Concat(Enumerable.Repeat(m.Groups["c"].Value, int.Parse(m.Groups["n"].Value))));

    private static ServiceOptions CorpusOptions(string profile)
    {
        var o = new ServiceOptions
        {
            AllowedSources = new() { "OSU_RAD" },
            AllowedStagingAes = new() { new ServiceOptions().DefaultStagingAe },
            AllowedStagingLists = new() { "Clinical" },
            AllowedDestinations = new() { "Research", "Research Data", "Temp Patient List" },
            ClinicalStagingLists = new() { "Clinical" },
            MaxRowsPerJob = 5,
            MaxConcurrentRetrievals = 1,
        };
        switch (profile)
        {
            case "move": o.AllowMoveFromStaging = true; break;
            case "empty": o.AllowedSources = new(); o.AllowedStagingAes = new(); o.AllowedStagingLists = new(); o.AllowedDestinations = new(); break;
        }
        return o;
    }

    // "name.profile-move.mimjob" uses the options profile "move"; other files use the default profile.
    private static string ProfileOf(string path)
    {
        var m = Regex.Match(Path.GetFileName(path), @"\.profile-(?<p>[a-z]+)\.");
        return m.Success ? m.Groups["p"].Value : "";
    }

    // Normalised messages: "Line n: " removed, errors and warnings alike.
    private static List<(string Origin, string Message)> ProduceCorpusMessages()
    {
        var produced = new List<(string, string)>();
        string Norm(string s) => Regex.Replace(s, @"\bLine \d+: ", "");

        // Decode: UTF-16 and invalid UTF-8 from files, oversize built in memory (a 10 MB file does not belong in git).
        var decodeFiles = Directory.GetFiles(Path.Combine(CorpusDir, "decode"));
        Assert.True(decodeFiles.Length >= 2, "DocsCorpus/decode should hold the UTF-16 and invalid UTF-8 files.");
        foreach (var f in decodeFiles)
        {
            var text = JobFileParser.Decode(File.ReadAllBytes(f), out var err);
            Assert.True(text is null && err is not null, $"{Path.GetFileName(f)} was expected to fail Decode.");
            produced.Add(("decode/" + Path.GetFileName(f), Norm(err!)));
        }
        Assert.Null(JobFileParser.Decode(new byte[JobFileParser.MaxFileBytes + 1], out var big));
        produced.Add(("decode/oversize (in memory)", Norm(big!)));

        // Parse: each corpus file with its options profile.
        var parseFiles = Directory.GetFiles(Path.Combine(CorpusDir, "parse"), "*.txt");
        Assert.True(parseFiles.Length >= 10, "DocsCorpus/parse is unexpectedly small.");
        foreach (var f in parseFiles)
        {
            var bytes = File.ReadAllBytes(f);
            var text = JobFileParser.Decode(bytes, out var decodeErr);
            Assert.True(text is not null, $"{Path.GetFileName(f)} must decode ({decodeErr}).");
            var result = JobFileParser.Parse(Expand(text!), CorpusOptions(ProfileOf(f)));
            foreach (var e in result.Errors.Concat(result.Warnings))
                produced.Add(("parse/" + Path.GetFileName(f), Norm(e)));
        }

        // LocationResolver.Resolve: built in code, there is no MIM here.
        var dup1 = Guid.NewGuid().ToString();
        var dup2 = Guid.NewGuid().ToString();
        var list = new List<DataLocation>
        {
            new() { UniqueId = Guid.NewGuid().ToString(), Type = "RPL", PatientListName = "Research" },
            new() { UniqueId = dup1, Type = "RPL", PatientListName = "Shared Name" },
            new() { UniqueId = dup2, Type = "RPL", PatientListName = "Shared Name" },
            new() { UniqueId = Guid.NewGuid().ToString(), Type = "DCM", AeTitle = "SOME_AE" },
        };
        foreach (var (reference, type) in new[] { ("No Such List", "RPL"), ("Shared Name", "RPL"), ("NO_SUCH_AE", "DCM") })
        {
            var r = new ResolvedLocations();
            Assert.Null(LocationResolver.Resolve(list, reference, type, "--destination (send-to destinations)", r));
            foreach (var e in r.Errors) produced.Add(($"LocationResolver.Resolve({reference}, {type})", Norm(e)));
        }
        return produced;
    }

    private static readonly System.Text.RegularExpressions.Regex RowPrefix = new(@"^(?:Skipped )?Line \d+: ");

    // A row message is "[Skipped ]Line n: error; error; error." Other messages are returned whole.
    private static IEnumerable<string> MessageParts(string message)
    {
        var m = RowPrefix.Match(message);
        if (!m.Success || !message.Contains("; ")) return new[] { message };
        return message[m.Length..].TrimEnd('.').Split("; ");
    }

    private static bool Matches(string message, Fragment f)
    {
        int at = 0;
        foreach (var part in f.Parts)
        {
            int i = message.IndexOf(part, at, StringComparison.Ordinal);
            if (i < 0) return false;
            at = i + part.Length;
        }
        return true;
    }

    // The fragments (as "part ... part" text) that have no single table row of the markdown holding every part as a
    // backtick token. A fragment whose parts are spread over two rows is not documented as one message.
    private static List<string> FragmentsNotInOneRow(string markdown, IEnumerable<Fragment> fragments)
    {
        var rows = TableRows(markdown);
        return fragments.Where(f => !rows.Any(row => f.Parts.All(part => DocText.HasToken(row, part))))
            .Select(f => string.Join(" ... ", f.Parts)).ToList();
    }

    private static readonly Regex SeparatorRow = new(@"^\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$", RegexOptions.Compiled);

    // Every row (header and body, separator rows excluded) of every real table outside fenced code blocks: a block of
    // lines that start with '|' whose second line is a separator row.
    private static List<string> TableRows(string markdown)
    {
        var rows = new List<string>();
        var block = new List<string>();
        bool inFence = false;

        void Flush()
        {
            if (block.Count >= 2 && SeparatorRow.IsMatch(block[1]))
                rows.AddRange(block.Where((_, i) => i != 1));
            block.Clear();
        }

        foreach (var raw in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("```") || line.StartsWith("~~~")) { Flush(); inFence = !inFence; continue; }
            if (inFence) continue;
            if (line.StartsWith('|')) block.Add(line);
            else Flush();
        }
        Flush();
        return rows;
    }

    [Fact]
    public void Helper_a_fragment_split_over_two_rows_is_not_in_one_row()
    {
        var oneRow = "| Message | Fix |\n|---|---|\n| `The job has` ... `rows; the limit is` ... | Split it. |\n| `Skipped` | x |\n";
        var twoRows = "| Message | Fix |\n|---|---|\n| `The job has` ... | Split it. |\n| `rows; the limit is` ... | Other. |\n| `Skipped` | x |\n";
        var fragments = new[] { new Fragment(false, "The job has", "rows; the limit is"), new Fragment(false, "Skipped") };

        Assert.Empty(FragmentsNotInOneRow(oneRow, fragments));
        Assert.Equal(new[] { "The job has ... rows; the limit is" }, FragmentsNotInOneRow(twoRows, fragments));

        // Rows outside a table (prose, or a fenced block) do not count as a row, and a part in the fix cell is still the same row.
        var proseAndFence = "`The job has` ... `rows; the limit is`\n\n```text\n| `The job has` | `rows; the limit is` |\n```\n";
        Assert.Single(FragmentsNotInOneRow(proseAndFence, fragments.Take(1)));
        var inFixCell = "| Message | Fix |\n|---|---|\n| `The job has` ... | See `rows; the limit is` |\n";
        Assert.Empty(FragmentsNotInOneRow(inFixCell, fragments.Take(1)));
        Assert.Single(FragmentsNotInOneRow(oneRow, new[] { new Fragment(false, "The job has", "never written") }));
    }

    [Fact]
    public void Test8_the_corpus_produces_every_fragment_and_every_fragment_is_in_the_faq()
    {
        var produced = ProduceCorpusMessages();

        // Every produced message is covered by a fragment (a new message needs a fragment and a faq.md entry).
        // A row's errors are joined with "; " into one message, so each part needs its own fragment.
        var unknown = produced.SelectMany(p => MessageParts(p.Message).Select(part => (p.Origin, Part: part)))
            .Where(p => !Fragments.Any(f => !f.FromSource && Matches(p.Part, f))).Select(p => $"{p.Origin}: {p.Part}").Distinct().ToList();
        Assert.True(unknown.Count == 0, "Messages with no fragment in the test table. Add a fragment, and document the message in faq.md:" +
                                       Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", unknown));

        // Every corpus fragment is produced by the corpus.
        var notProduced = Fragments.Where(f => !f.FromSource && !produced.Any(p => Matches(p.Message, f))).Select(f => string.Join(" ... ", f.Parts)).ToList();
        Assert.True(notProduced.Count == 0, "Fragments the corpus does not produce. Add a corpus file, or remove the fragment:" +
                                           Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", notProduced));

        // The IntakeWorker literals exist in the source (and the oversize message there is the same as Decode's).
        var intake = CodeOf("IntakeWorker.cs");
        var notInSource = Fragments.Where(f => f.FromSource).SelectMany(f => f.Parts).Append("The file is larger than").Where(p => !intake.Contains(p)).ToList();
        Assert.True(notInSource.Count == 0, "Literals not found in IntakeWorker.cs: " + string.Join(" | ", notInSource));

        // Every fragment is documented in one table row of faq.md: all of its parts are backtick tokens in the same row.
        NoneMissing("rejection message fragments (all parts as backtick tokens in one table row)", "docs/guide/faq.md",
            FragmentsNotInOneRow(Guide("faq.md"), Fragments));
    }

    // ------------------------------------------------------------------------------------------------- 9

    // Fenced code blocks (``` or ~~~, any info string) whose first non-blank line is the job format line. Line is the line
    // of the opening fence, Text the lines between the fences. An unclosed fence runs to the end of the text.
    private static readonly Regex FenceOpen = new(@"^ {0,3}(?<m>`{3,}|~{3,})", RegexOptions.Compiled);

    private static List<(int Line, string Text)> InlineJobBlocks(string markdown)
    {
        var blocks = new List<(int Line, string Text)>();
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var open = FenceOpen.Match(lines[i]);
            if (!open.Success) continue;
            var marker = open.Groups["m"].Value;
            int j = i + 1;
            while (j < lines.Length && !lines[j].TrimStart().StartsWith(marker, StringComparison.Ordinal)) j++;
            var body = lines.Skip(i + 1).Take(j - i - 1).ToArray();
            var first = body.FirstOrDefault(l => l.Trim().Length > 0);
            if (first is not null && first.Trim() == "#!MIMJOB v1") blocks.Add((i + 1, string.Join("\n", body)));
            i = j;
        }
        return blocks;
    }

    private sealed record Allowed(string File, string Value);

    // Scans each corpus text (name relative to DocsCorpus, e.g. "parse/row-errors.txt") once, as a job file. Returns the
    // violations no allowance covers, and the allowances that covered nothing. An allowance covers a violation in its file
    // when the violating line contains its value.
    private static (List<string> Violations, List<string> Unused) ScanCorpusTexts(IReadOnlyDictionary<string, string> texts, IReadOnlyList<Allowed> allowed)
    {
        var violations = new List<string>();
        var used = new bool[allowed.Count];
        foreach (var (rel, text) in texts.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            // PhiScan reads job files by extension; the name shown is the corpus path.
            var shown = "DocsCorpus/" + rel;
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (var v in PhiScan.Scan(new[] { new KeyValuePair<string, string>(shown + ".mimjob", text) }))
            {
                var m = Regex.Match(v[(shown.Length + ".mimjob".Length)..], @"^:(?<l>\d+):");
                var line = m.Success ? lines[int.Parse(m.Groups["l"].Value) - 1] : "";
                var covering = Enumerable.Range(0, allowed.Count).Where(i => allowed[i].File == rel && line.Contains(allowed[i].Value, StringComparison.Ordinal)).ToList();
                foreach (var i in covering) used[i] = true;
                if (covering.Count == 0) violations.Add(shown + v[(shown.Length + ".mimjob".Length)..]);
            }
        }
        var unused = Enumerable.Range(0, allowed.Count).Where(i => !used[i]).Select(i => $"{allowed[i].File}: '{allowed[i].Value}'").ToList();
        return (violations, unused);
    }

    // The deliberately bad values of the rejection corpus (they are what the parser is meant to reject). The test fails
    // when one of these stops matching, so the list cannot go stale.
    private static readonly Allowed[] CorpusAllowed =
    {
        new("parse/row-errors.txt", "9.07953E+08"),
        new("parse/skip-warnings.txt", "not a number!"),
    };

    private static string SevenDigits => string.Concat(Enumerable.Range(1, 7).Select(i => (char)('0' + i % 10)));

    [Fact]
    public void Helper_inline_job_blocks_are_found_by_first_non_blank_line_in_any_fence()
    {
        var md = string.Join("\n",
            "intro", "",
            "```text", "#!MIMJOB v1", "A", "```", "",
            "~~~csv", "", "  #!MIMJOB v1  ", "B", "~~~", "",
            "```", "#!MIMJOB v1", "C", "```", "",
            "   ```powershell", "#!MIMJOB v1", "D", "   ```", "",
            "```text", "request_id,mrn", "#!MIMJOB v1", "not first", "```", "",
            "Inline `#!MIMJOB v1` in prose, and a line outside any fence:", "#!MIMJOB v1", "",
            "```text", "# comment first", "#!MIMJOB v1", "```", "",
            "```text", "#!MIMJOB v2", "```", "",
            "```text", "#!MIMJOB v1", "E (never closed)");
        var blocks = InlineJobBlocks(md);
        Assert.Equal(new[] { "A", "B", "C", "D", "E (never closed)" }, blocks.Select(b => b.Text.Trim().Split('\n').Last().Trim()).ToArray());
        Assert.Equal(new[] { 3, 8, 14, 19 }, blocks.Take(4).Select(b => b.Line).ToArray());
        Assert.Empty(InlineJobBlocks("no fences here\n#!MIMJOB v1\n"));
    }

    [Fact]
    public void Helper_corpus_values_are_allowed_by_file_and_value_and_stale_allowances_are_reported()
    {
        var bad = "#!MIMJOB v1\n#MIM --job-name=x\nrequest_id,mrn,reference_date\nR1,SYNTH0001,2025-01-15\nR2," + SevenDigits + ",2025-01-16\n";
        var texts = new Dictionary<string, string> { ["parse/bad.txt"] = bad, ["parse/clean.txt"] = bad.Replace(SevenDigits, "SYNTH0002") };

        // Nothing allowed: the bad value is reported, once, with the file name (and not the clean file).
        var (all, none) = ScanCorpusTexts(texts, Array.Empty<Allowed>());
        var one = Assert.Single(all);
        Assert.Contains("parse/bad.txt", one);
        Assert.DoesNotContain(SevenDigits, one);
        Assert.Empty(none);

        // Allowed by file and value: nothing left, nothing unused.
        var (left, unused) = ScanCorpusTexts(texts, new[] { new Allowed("parse/bad.txt", SevenDigits) });
        Assert.Empty(left);
        Assert.Empty(unused);

        // The right value for the wrong file, and the wrong value for the right file, allow nothing; both allowances are unused.
        var (stillBad, staleOnes) = ScanCorpusTexts(texts, new[] { new Allowed("parse/clean.txt", SevenDigits), new Allowed("parse/bad.txt", "9999999") });
        Assert.Single(stillBad);
        Assert.Equal(2, staleOnes.Count);

        // An allowance for a value that no longer appears (the file was fixed) is reported as unused.
        var (_, stale) = ScanCorpusTexts(texts, new[] { new Allowed("parse/bad.txt", SevenDigits), new Allowed("parse/clean.txt", "SYNTH0002") });
        Assert.Single(stale);
    }

    [Fact]
    public void Test9_no_PHI_shaped_text_in_the_documentation_sources()
    {
        // Markdown, job files and CSV, as the spec says. (Generated HTML is scanned by the site tests.)
        string[] kinds = { ".md", ".mimjob", ".csv" };
        string[] roots = { Path.Combine(Root, "docs"), Path.Combine(Root, "examples") };
        var files = roots.Where(Directory.Exists)
            .SelectMany(r => Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(Root, f).Split(Path.DirectorySeparatorChar).Contains("vendor"))
            .Append(Path.Combine(Root, "README.md"))
            .Append(Path.Combine(Root, "tools", "DocsBuilder", "README.md"))
            .Where(f => kinds.Contains(Path.GetExtension(f).ToLowerInvariant()) && File.Exists(f))
            .ToList();
        Assert.True(files.Count >= 20, "Too few documentation files were found to scan: " + files.Count);
        Assert.Contains(files, f => f.EndsWith("job-template.csv"));
        Assert.Contains(files, f => f.EndsWith("closest-mr-study.mimjob"));
        var builderReadme = Path.Combine(Root, "tools", "DocsBuilder", "README.md");
        if (File.Exists(builderReadme)) Assert.Contains(builderReadme, files);

        var violations = PhiScan.ScanFiles(files, Root);
        Assert.True(violations.Count == 0, $"PHI-shaped text ({violations.Count}):{Environment.NewLine}  " + string.Join(Environment.NewLine + "  ", violations));

        // The scan must not go vacuous: the files known to hold an mrn column, and some markdown page, each contribute one.
        var counts = PhiScan.CountMrnColumnsInFiles(files, Root);
        Assert.True(counts.GetValueOrDefault("docs/templates/job-template.csv") >= 1, "job-template.csv contributes no mrn column to the PHI scan.");
        Assert.True(counts.GetValueOrDefault("examples/closest-mr-study.mimjob") >= 1, "closest-mr-study.mimjob contributes no mrn column to the PHI scan.");
        Assert.True(counts.Any(kv => kv.Value >= 1 && kv.Key.StartsWith("docs/", StringComparison.Ordinal) && kv.Key.EndsWith(".md", StringComparison.OrdinalIgnoreCase)),
            "No markdown file under docs/ contributes an mrn column to the PHI scan.");
    }

    [Fact]
    public void Test9_the_rejection_corpus_has_no_PHI_shaped_text_apart_from_its_deliberately_bad_values()
    {
        // Every corpus file is scanned as a job file. Latin-1 never fails, and a byte order mark selects UTF-8 or UTF-16,
        // so the two decode-error files are read too.
        var texts = Directory.GetFiles(CorpusDir, "*.txt", SearchOption.AllDirectories).ToDictionary(
            f => Path.GetRelativePath(CorpusDir, f).Replace('\\', '/'),
            f => { using var r = new StreamReader(f, Encoding.Latin1, detectEncodingFromByteOrderMarks: true); return r.ReadToEnd(); });
        Assert.True(texts.Count >= 10, "Too few corpus files were found to scan: " + texts.Count);

        var (violations, unused) = ScanCorpusTexts(texts, CorpusAllowed);
        Assert.True(violations.Count == 0, $"PHI-shaped text in the corpus ({violations.Count}); fix it, or allow-list the file and value if the parser is meant to reject it:{Environment.NewLine}  " + string.Join(Environment.NewLine + "  ", violations));
        Assert.True(unused.Count == 0, $"Allow-list entries that match nothing any more ({unused.Count}); remove them:{Environment.NewLine}  " + string.Join(Environment.NewLine + "  ", unused));
    }

    [Fact]
    public void Test9_job_examples_written_inline_in_the_docs_parse_cleanly()
    {
        var docs = Path.Combine(Root, "docs");
        var pages = Directory.EnumerateFiles(docs, "*.md", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Root, f).Split(Path.DirectorySeparatorChar).Contains("vendor")).OrderBy(f => f, StringComparer.Ordinal).ToList();

        var failures = new List<string>();
        int found = 0;
        foreach (var page in pages)
            foreach (var (line, text) in InlineJobBlocks(File.ReadAllText(page)))
            {
                found++;
                failures.AddRange(ExampleFailures($"{Path.GetRelativePath(Root, page).Replace('\\', '/')}:{line}", text));
            }

        Assert.True(found >= 4, "Expected at least the 4 inline job examples (submitter-guide.md, examples.md x3), found " + found);
        Assert.True(failures.Count == 0, "Inline job examples that do not parse cleanly:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", failures));
    }

    // ------------------------------------------------------------------------------------------------ 10

    // Values for the template's <placeholders>. A new placeholder in the template (or a stale entry here) fails the test.
    private static readonly Dictionary<string, string> TemplateValues = new()
    {
        ["<job-name>"] = "Template-Check",
        ["<your-username>"] = "test-user",
        ["<irb-or-project-number>"] = "IRB-0000",
        ["<short-description>"] = "Template check",
        ["<destination-patient-list>"] = "Temp Patient List",
        ["<modalities>"] = "MR",
        ["<days>"] = "15",
        ["<selection-rule>"] = "CLOSEST_STUDY",
        ["<terms-separated-by-semicolons>"] = "localizer;scout",
        ["<reject-or-skip>"] = "reject", // not "skip": a bad row would then be dropped silently instead of failing the test
    };

    private static ServiceOptions ExampleOptions() => new()
    {
        AllowedSources = new() { "OSU_RAD" },
        AllowedStagingAes = new() { new ServiceOptions().DefaultStagingAe },
        AllowedStagingLists = new() { "Clinical" },
        AllowedDestinations = new() { "Research", "Research Data", "Temp Patient List" },
    };

    // The lines the parser reads: everything except comments. "#MIM" lines are directives, so they are read; other lines
    // that start with '#' (the format line included) are not.
    private static string ParserLines(string text) =>
        string.Join("\n", text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Where(l => !l.StartsWith('#') || l.StartsWith("#MIM")));

    // Any <...> token (whatever it holds), and the words TODO, TBD and XXX.
    private static readonly Regex PlaceholderToken = new(@"<[^<>\r\n]+>", RegexOptions.Compiled);
    private static readonly Regex WorkMarker = new(@"\b(?:TODO|TBD|XXX)\b", RegexOptions.Compiled);

    private static List<string> Placeholders(string text) =>
        PlaceholderToken.Matches(ParserLines(text)).Select(m => m.Value).Distinct().ToList();

    private static List<string> UnresolvedMarkers(string text)
    {
        var lines = ParserLines(text);
        return PlaceholderToken.Matches(lines).Concat(WorkMarker.Matches(lines)).Select(m => m.Value).Distinct().ToList();
    }

    private static string Substitute(string text)
    {
        foreach (var (placeholder, value) in TemplateValues) text = text.Replace(placeholder, value);
        return text;
    }

    // Why a job text is not a clean example: placeholders left after substitution, parse errors, parser warnings, no
    // rows, skipped rows. Empty when it parses cleanly.
    private static List<string> ExampleFailures(string label, string text)
    {
        var failures = new List<string>();
        var filled = Substitute(text);
        failures.AddRange(UnresolvedMarkers(filled).Select(m => $"{label}: unresolved placeholder or marker {m}"));
        var r = JobFileParser.Parse(filled, ExampleOptions());
        failures.AddRange(r.Errors.Select(e => $"{label}: {e}"));
        failures.AddRange(r.Warnings.Select(w => $"{label}: warning: {w}"));
        if (r.Errors.Count == 0 && r.Job is { Rows.Count: 0 }) failures.Add($"{label}: no rows");
        if (r.SkippedRows > 0) failures.Add($"{label}: {r.SkippedRows} row(s) skipped");
        return failures;
    }

    private const string CleanJob =
        "#!MIMJOB v1\n#MIM --job-name=Helper-Check\n#MIM --owner=tester\n#MIM --destination=Temp Patient List\n#MIM --modalities=MR\n" +
        "request_id,mrn,reference_date,study_description_contains,comment\nR1,SYNTH0001,2025-01-15,,ok\n";

    [Fact]
    public void Helper_a_parser_warning_fails_an_example()
    {
        Assert.Empty(ExampleFailures("clean", CleanJob));

        // '#' inside an --exclude-series term is accepted with a warning, not an error.
        var warns = CleanJob.Replace("#MIM --modalities=MR\n", "#MIM --modalities=MR\n#MIM --exclude-series=scout #later\n");
        var r = JobFileParser.Parse(warns, ExampleOptions());
        Assert.Empty(r.Errors);
        Assert.NotEmpty(r.Warnings);
        var failures = ExampleFailures("warn", warns);
        Assert.Contains(failures, f => f.StartsWith("warn: ") && f.Contains("warning", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("#MIM --description=<Some Value>")]
    [InlineData("#MIM --description=<REPLACE_ME>")]
    [InlineData("#MIM --description=<a>text<b>")]
    [InlineData("#MIM --description=TODO")]
    [InlineData("#MIM --description=fill in TBD")]
    [InlineData("#MIM --description=XXX")]
    public void Helper_any_angle_bracket_token_or_TODO_TBD_XXX_in_a_parser_line_is_rejected(string directive)
    {
        var text = CleanJob.Replace("#MIM --modalities=MR\n", "#MIM --modalities=MR\n" + directive + "\n");
        Assert.NotEmpty(UnresolvedMarkers(text));
        Assert.Contains(ExampleFailures("x", text), f => f.Contains("unresolved placeholder or marker"));
    }

    [Fact]
    public void Helper_markers_in_comments_and_known_placeholders_are_not_flagged()
    {
        var comments = "#!MIMJOB v1\n# Replace <anything> here. TODO TBD XXX are only words in a comment.\n" + CleanJob["#!MIMJOB v1\n".Length..];
        Assert.Empty(UnresolvedMarkers(comments));
        Assert.Empty(ExampleFailures("c", comments));
        // A placeholder that the table knows is substituted before the check.
        Assert.Empty(ExampleFailures("k", CleanJob.Replace("Helper-Check", "<job-name>")));
        Assert.Contains(ExampleFailures("k", CleanJob.Replace("Helper-Check", "<job-nam>")), f => f.Contains("<job-nam>"));
    }

    [Fact]
    public void Test10_examples_and_the_template_parse_without_errors()
    {
        var examples = Directory.GetFiles(Path.Combine(Root, "examples"), "*.mimjob").OrderBy(f => f).ToList();
        Assert.True(examples.Count >= 4, "expected at least the four shipped examples, found " + examples.Count);

        var failures = new List<string>();
        foreach (var f in examples)
        {
            var text = JobFileParser.Decode(File.ReadAllBytes(f), out var err);
            if (text is null) { failures.Add($"{Path.GetFileName(f)}: {err}"); continue; }
            failures.AddRange(ExampleFailures(Path.GetFileName(f), text));
        }

        var template = File.ReadAllText(Path.Combine(Root, "docs", "templates", "job-template.csv"));
        // Placeholders in the lines the parser reads (not in "# ..." comments, which may mention the word as prose).
        SameSet("template placeholders", TemplateValues.Keys, Placeholders(template));
        failures.AddRange(ExampleFailures("job-template.csv", template));

        Assert.True(failures.Count == 0, "Examples that do not parse:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", failures));
    }
}
