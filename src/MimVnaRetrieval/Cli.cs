using System.Text;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval;

/// <summary>
/// Command-line front end. When the first program argument is one of the commands below, <c>MimVnaRetrieval.exe</c> runs the
/// command and exits instead of starting the Windows service.
/// Every command first loads <c>appsettings.json</c> (plus environment variables) and reads the <c>Service</c> settings. If they
/// fail validation (or appsettings.json is missing) the command stops with an unhandled exception before it runs; this is not
/// exit code 2.
/// <list type="bullet">
/// <item><description><c>validate &lt;file.mimjob&gt; [--resolve]</c>: checks a job file with the same decoder and parser as the service
/// and prints errors, warnings and a summary. Needs no SQL and no MIM. With <c>--resolve</c> it also looks the source, staging AE,
/// staging list and destination up in MIM (needs the token file and a reachable MIM). Exit 0 when VALID, 1 when INVALID or the file argument is missing.</description></item>
/// <item><description><c>protect-token</c>: prompts for the MIM Assistant bearer token (input hidden) and stores it DPAPI-encrypted at
/// <c>MimApi:TokenFile</c>. Needs neither SQL nor MIM. Exit 0 when saved, 1 when fewer than 20 characters were typed (nothing saved).</description></item>
/// <item><description><c>locations</c>: lists the MIM search sources and send-to destinations of type DCM or RPL, bypassing the location cache.
/// Needs MIM and the token file; no SQL. Exit 0.</description></item>
/// <item><description><c>status [jobId]</c>: needs SQL. With a numeric job id shows that job (exit 1 when it does not exist); otherwise lists jobs in
/// status VALIDATED or RUNNING (a non-numeric argument is ignored). Each line shows the request counts per status, then
/// <c>UNLISTED_COPIES=n</c> when copies of the job finished with an unlisted-series warning. Exit 0.</description></item>
/// <item><description><c>cancel &lt;jobId&gt;</c>: needs SQL. Flags an active job for cancellation, recording <c>DOMAIN\user</c> of the caller. Work not yet
/// sent to MIM stops on the next engine cycle; transfers already in MIM finish. Exit 0 when flagged, 1 when the id is missing, not numeric, or the job is not active.</description></item>
/// <item><description><c>help</c>, <c>--help</c>, <c>-h</c>: print usage, exit 0. Any other first argument that reaches <see cref="RunAsync"/> also prints usage.</description></item>
/// </list>
/// Exit codes: 0 success, 1 the command ran but reported a problem, 2 an error caught while the command ran (message on stderr,
/// for example invalid MimApi settings, unreachable SQL or MIM, an unreadable file or a missing token folder). Invalid Service
/// settings end in an unhandled exception instead (see above).
/// </summary>
public static class Cli
{
    private static readonly string[] Commands = { "validate", "protect-token", "locations", "status", "cancel", "help", "--help", "-h" };

    /// <summary>Tells whether a program argument is a command-line command (<c>validate</c>, <c>protect-token</c>, <c>locations</c>, <c>status</c>,
    /// <c>cancel</c>, <c>help</c>, <c>--help</c> or <c>-h</c>), ignoring case.</summary>
    /// <param name="arg">The first program argument.</param>
    /// <returns>True when the program should run <see cref="RunAsync"/> instead of starting the service.</returns>
    public static bool IsCommand(string arg) => Commands.Contains(arg, StringComparer.OrdinalIgnoreCase);

    /// <summary>Runs one command: builds configuration and the service provider, dispatches on <c>args[0]</c> (case-insensitive) and
    /// converts any exception into an error message and exit code 2.</summary>
    /// <param name="args">The program arguments; <c>args[0]</c> is the command, so the array must not be empty (check with <see cref="IsCommand"/> first).</param>
    /// <returns>The process exit code: 0 success, 1 the command reported a problem, 2 unhandled error.</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .AddEnvironmentVariables()
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning));
        ServiceSetup.Configure(services, config);
        await using var sp = services.BuildServiceProvider();
        var opt = sp.GetRequiredService<IOptions<ServiceOptions>>().Value;
        using var cts = new CancellationTokenSource();
        var ct = cts.Token;

        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "validate": return await ValidateAsync(args, opt, sp, ct);
                case "protect-token": return ProtectToken(sp);
                case "locations": return await LocationsAsync(sp, ct);
                case "status": return await StatusAsync(args, sp, ct);
                case "cancel": return await CancelAsync(args, sp, ct);
                default: PrintHelp(); return 0;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 2;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            MimVnaRetrieval - run with no arguments as a Windows service, or:

              validate <file.mimjob> [--resolve]  Check a job file. --resolve also checks location names against MIM.
              protect-token                       Store the MIM Assistant bearer token for this machine (DPAPI).
              locations                           List MIM search sources and send-to destinations.
              status [jobId]                      Show progress for recent jobs or one job.
              cancel <jobId>                      Cancel work not yet submitted to MIM.
            """);
    }

    private static async Task<int> ValidateAsync(string[] args, ServiceOptions opt, IServiceProvider sp, CancellationToken ct)
    {
        if (args.Length < 2) { Console.Error.WriteLine("Usage: validate <file.mimjob> [--resolve]"); return 1; }
        // Decode exactly as the service does, so 'validate' cannot pass a file the service would reject.
        var text = JobFileParser.Decode(await File.ReadAllBytesAsync(args[1], ct), out var decodeError);
        if (text is null) { Console.WriteLine("ERROR   " + decodeError); Console.WriteLine("Result: INVALID"); return 1; }
        var r = JobFileParser.Parse(text, opt);

        foreach (var e in r.Errors) Console.WriteLine("ERROR   " + e);
        foreach (var w in r.Warnings) Console.WriteLine("WARNING " + w);
        if (!r.IsValid) { Console.WriteLine("Result: INVALID"); return 1; }

        var job = r.Job!;
        var plan = WindowPlanner.Plan(job, opt.MaxMergedWindowDays);
        Console.WriteLine($"""
            Job name      : {job.JobName}
            Owner         : {job.Owner}
            Source        : {job.Source}
            Staging AE    : {job.StagingAe}
            Staging list  : {job.StagingList}
            Destination   : {job.Destination} ({job.FinalOperation})
            Modalities    : {string.Join(", ", job.Modalities)}
            Window        : reference date ± {job.WindowDays} days
            Selection     : {job.SelectionRule}
            Excluded      : {(job.ExcludeSeries.Count == 0 ? "(none)" : string.Join("; ", job.ExcludeSeries))}
            Requests      : {job.Rows.Count} ({job.Rows.Select(x => x.Mrn).Distinct(StringComparer.OrdinalIgnoreCase).Count()} patients, {r.SkippedRows} skipped)
            VNA retrievals: {plan.Count} after merging overlapping windows
            """);

        if (args.Skip(2).Any(a => a.Equals("--resolve", StringComparison.OrdinalIgnoreCase)))
        {
            var loc = await sp.GetRequiredService<LocationResolver>().ResolveAsync(job, ct);
            foreach (var e in loc.Errors) Console.WriteLine("ERROR   " + e);
            if (loc.Errors.Count > 0) { Console.WriteLine("Result: INVALID (locations)"); return 1; }
            Console.WriteLine($"Resolved: {loc.Source!.DisplayName} -> {loc.Staging!.DisplayName} -> [{loc.StagingList!.DisplayName}] -> [{loc.Destination!.DisplayName}]");
        }

        Console.WriteLine("Result: VALID");
        return 0;
    }

    /// <summary>Applies one hidden keystroke to the token buffer: Backspace deletes the last character; arrows, Tab, Esc and other control keys are ignored.</summary>
    /// <param name="sb">The token typed so far; changed in place.</param>
    /// <param name="key">The key just read from the console (Enter is handled by the caller).</param>
    internal static void ApplyTokenKey(StringBuilder sb, ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; return; }
        if (key.KeyChar == '\0' || char.IsControl(key.KeyChar)) return;
        sb.Append(key.KeyChar);
    }

    private static int ProtectToken(IServiceProvider sp)
    {
        var path = sp.GetRequiredService<IOptions<MimApiOptions>>().Value.TokenFile;
        Console.Write("Paste the MIM Assistant bearer token (input hidden), then press Enter: ");
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            ApplyTokenKey(sb, key);
        }
        Console.WriteLine();
        if (sb.Length < 20) { Console.Error.WriteLine("That does not look like a token; nothing was saved."); return 1; }
        TokenStore.Save(path, sb.ToString());
        Console.WriteLine($"Token saved to {path} (DPAPI, LocalMachine). Restrict this folder to Administrators and the service account.");
        return 0;
    }

    private static async Task<int> LocationsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var (sources, destinations) = await sp.GetRequiredService<LocationResolver>().GetAllAsync(ct, refresh: true);
        void Print(string title, IEnumerable<DataLocation> list)
        {
            Console.WriteLine($"\n{title}");
            foreach (var l in list.Where(l => l.Type is "DCM" or "RPL").OrderBy(l => l.Type).ThenBy(l => l.DisplayName))
                Console.WriteLine($"  {l.Type,-4} {l.DisplayName,-55} {l.UniqueId}");
        }
        Print("Search sources (usable for --source and --staging-list):", sources);
        Print("Send-to destinations (usable for --staging-ae and --destination):", destinations);
        return 0;
    }

    private static async Task<int> StatusAsync(string[] args, IServiceProvider sp, CancellationToken ct)
    {
        var repo = sp.GetRequiredService<Repository>();
        IEnumerable<JobRecord> jobs;
        if (args.Length > 1 && long.TryParse(args[1], out var id))
        {
            var j = await repo.GetJobAsync(id, ct);
            if (j is null) { Console.Error.WriteLine($"Job {id} not found."); return 1; }
            jobs = new[] { j };
        }
        else
        {
            jobs = await repo.GetJobsByStatusAsync(new[] { JobStatus.Validated, JobStatus.Running }, ct);
        }

        foreach (var j in jobs)
            Console.WriteLine(await StatusLineAsync(repo, j, ct));
        return 0;
    }

    /// <summary>Reads a job's request counts and warned copies and formats its <c>status</c> line (<see cref="StatusLine"/>).</summary>
    /// <param name="repo">The repository.</param>
    /// <param name="job">The job.</param>
    /// <param name="ct">Cancels the database calls.</param>
    /// <returns>The line, without a line break.</returns>
    internal static async Task<string> StatusLineAsync(Repository repo, JobRecord job, CancellationToken ct) =>
        StatusLine(job, await repo.GetRequestStatusCountsAsync(job.JobId, ct), await repo.CountWarnedCopiesForJobAsync(job.JobId, ct));

    /// <summary>One line of the <c>status</c> command: job id, name, status and destination, then the request counts per status,
    /// then <c>UNLISTED_COPIES=n</c> when n is above 0 (as at the end of the job's close-out audit detail).</summary>
    /// <param name="job">The job.</param>
    /// <param name="counts">The job's request counts per status.</param>
    /// <param name="unlistedCopies">The job's warned copies (<see cref="Repository.CountWarnedCopiesForJobAsync"/>).</param>
    /// <returns>The line, without a line break.</returns>
    internal static string StatusLine(JobRecord job, IReadOnlyDictionary<string, int> counts, int unlistedCopies)
    {
        var parts = counts.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value}").ToList();
        if (unlistedCopies > 0)
            parts.Add($"UNLISTED_COPIES={unlistedCopies}");
        return $"{job.JobId,6}  {job.JobName,-30} {job.Status,-22} -> {job.DestinationName,-20} " + string.Join("  ", parts);
    }

    private static async Task<int> CancelAsync(string[] args, IServiceProvider sp, CancellationToken ct)
    {
        if (args.Length < 2 || !long.TryParse(args[1], out var id)) { Console.Error.WriteLine("Usage: cancel <jobId>"); return 1; }
        var requestedBy = $"{Environment.UserDomainName}\\{Environment.UserName}";
        var n = await sp.GetRequiredService<Repository>().RequestCancelAsync(id, requestedBy, ct);
        Console.WriteLine(n == 1
            ? $"Cancellation requested for job {id}. Pending work stops on the next engine cycle; transfers already in MIM will finish."
            : $"Job {id} is not active.");
        return n == 1 ? 0 : 1;
    }
}
