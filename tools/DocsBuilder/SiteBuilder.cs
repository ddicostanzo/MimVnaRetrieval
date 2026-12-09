using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DocsBuilder;

/// <summary>Builds the user and staff sites from a manifest and Markdown sources.</summary>
public static class SiteBuilder
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Use<MermaidExtension>()
        .Build();

    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>Builds both sites into <see cref="BuildOptions.OutDir"/>. On any error the old output is left untouched.</summary>
    public static BuildResult Build(BuildOptions options)
    {
        var result = new BuildResult();
        var errors = new ErrorList(result.Errors);
        var start = Path.GetFullPath(options.StartDirectory);

        var root = options.Root != null ? Path.GetFullPath(options.Root, start) : RootLocator.Find(start);
        if (root == null)
        {
            errors.Add(new BuildError(start, 0, $"could not find {RootLocator.SolutionFile} in this folder or above; pass --root"));
            return result;
        }
        result.Root = root;

        var manifestPath = options.ManifestPath != null
            ? Path.GetFullPath(options.ManifestPath, start)
            : Path.Combine(root, "docs", "guide", "site.json");
        var manifestName = Display(root, manifestPath);
        var manifest = SiteManifest.Load(manifestPath, manifestName, result.Errors);
        if (manifest == null) return result;

        Validate(manifest, root, manifestName, errors, reserveApi: options.XmlDocPath != null);
        var assets = FindAssets(root, errors);
        var api = options.XmlDocPath != null ? LoadApi(Path.GetFullPath(options.XmlDocPath, start), root, errors) : null;
        if (!result.Success) return result;

        result.Commit = GitInfo.ShortCommit(root, options.GitExecutable);
        var footer = $"Built {(options.Now ?? DateTime.Now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} from {result.Commit}";

        var outDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.OutDir, start));
        var temp = outDir + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(temp);
            foreach (var site in SiteManifest.SiteNames)
                result.PagesPerSite[site] = new SiteJob(site, root, manifest, assets, footer, errors, site == "staff" ? api : null).Build(Path.Combine(temp, site));
            if (result.Success)
            {
                // Any Swap failure is an output error, not only an IO or permission one: Swap has already rolled back
                // (or named what it could not restore), so nothing is left to unwind here.
                try { Swap(temp, outDir, options.Move); }
                catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException)) { OutputError(ex); }
                if (result.Success) result.ApiPages = api?.Count ?? 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            OutputError(ex);
        }
        finally
        {
            TryDelete(temp);
        }
        return result;

        void OutputError(Exception ex)
        {
            if (ex is SwapRestoreException) result.PreviousOutputIntact = false;
            errors.Add(new BuildError(Display(root, outDir), 0, "could not write the output: " + ex.Message));
        }
    }

    /// <summary>
    /// Moves the new sites into place. Old sites are first renamed aside (not deleted), so if any rename or move
    /// fails the old output is restored and the caller reports the error; old copies are deleted only after every
    /// new site is in place, and a failure to delete one (of any kind) is ignored. The rollback never deletes a live site folder: a placed new site is moved aside, its
    /// previous copy is moved back, and only then is the moved-aside new site deleted. A placed site that cannot be
    /// moved aside, or whose previous copy cannot be moved back (the new site is then moved back in), stays live as a
    /// whole new site (so the result can mix old and new sites) and is named in a <see cref="SwapRestoreException"/>
    /// with the path of its parked previous copy. Each rollback step catches any exception, not only IO errors, so
    /// the rollback always runs to the end.
    /// If a discarded new site cannot be deleted, its path is added to the error message when the original failure is
    /// an <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>: a plain <see cref="IOException"/>
    /// wrapping the original when the old output was otherwise restored, else the restore exception's message.
    /// </summary>
    /// <param name="temp">Folder holding the newly built sites.</param>
    /// <param name="outDir">Output folder holding the live sites.</param>
    /// <param name="move">Directory move; defaults to <see cref="Directory.Move(string, string)"/>. A test seam.</param>
    /// <param name="delete">Recursive directory delete, used for every delete inside this method; defaults to deleting
    /// the folder if it exists. A test seam.</param>
    /// <param name="sites">Site folder names to swap, in order; defaults to <see cref="SiteManifest.SiteNames"/>. A test
    /// seam.</param>
    public static void Swap(string temp, string outDir, Action<string, string>? move = null, Action<string>? delete = null,
        IReadOnlyList<string>? sites = null)
    {
        move ??= Directory.Move;
        delete ??= d => { if (Directory.Exists(d)) Directory.Delete(d, true); };
        sites ??= SiteManifest.SiteNames;
        Directory.CreateDirectory(outDir);
        var tag = ".old-" + Guid.NewGuid().ToString("N");
        var parked = new List<(string Live, string Aside)>();
        var placed = new List<string>();
        try
        {
            foreach (var site in sites)
            {
                var live = Path.Combine(outDir, site);
                if (!Directory.Exists(live)) continue;
                move(live, live + tag);
                parked.Add((live, live + tag));
            }
            foreach (var site in sites)
            {
                var live = Path.Combine(outDir, site);
                move(Path.Combine(temp, site), live);
                placed.Add(live);
            }
        }
        catch (Exception failure)
        {
            // Roll back. A live site path is never deleted in place: a move failure is usually a lock, and the same lock
            // would stop Directory.Delete partway and leave a half site live. Each placed new site is moved aside to
            // "<live>.old-<id>-new", its parked previous copy (if any) is moved back, and only then is the "-new" copy
            // deleted. A placed site that cannot be moved aside stays live as a whole new site; one whose previous copy
            // cannot be moved back is moved back in as the new site. Either is listed in the exception, so the result can
            // be a mix of old and new sites (each whole). Every rollback step catches any exception and records it, so
            // one odd failure never stops the later sites from being restored. A discarded "-new" folder that cannot be
            // deleted is left behind and named in the error, but only when the original failure is an IO or permission
            // error.
            var notRestored = new List<string>();
            var leftovers = new List<string>();
            var handled = new HashSet<string>();
            foreach (var live in placed)
            {
                handled.Add(live);
                var discard = live + tag + "-new";
                var previous = parked.Where(p => p.Live == live).Select(p => p.Aside).FirstOrDefault();
                try { move(live, discard); }
                catch (Exception)
                {
                    notRestored.Add(previous != null
                        ? $"{live} (left as the new site; the previous copy is at {previous})"
                        : $"{live} (left as the new site; there was no previous copy)");
                    continue;
                }
                if (previous != null)
                {
                    try { move(previous, live); }
                    catch (Exception restoreError)
                    {
                        try
                        {
                            move(discard, live);
                            notRestored.Add($"{live} (left as the new site; the previous copy is at {previous}: {restoreError.Message})");
                        }
                        catch (Exception)
                        {
                            notRestored.Add($"{live} (no live site; the new site is at {discard} and the previous copy is at {previous}: {restoreError.Message})");
                        }
                        continue;
                    }
                }
                try { delete(discard); }
                catch (Exception) { leftovers.Add(discard); }
            }
            foreach (var (live, aside) in parked)
            {
                if (handled.Contains(live)) continue;
                if (Directory.Exists(live)) { notRestored.Add($"{live} (the previous copy is at {aside})"); continue; }
                try { move(aside, live); }
                catch (Exception ex) { notRestored.Add($"{live} (the previous copy is at {aside}: {ex.Message})"); }
            }
            var reportLeftovers = leftovers.Count > 0 && (failure is IOException or UnauthorizedAccessException);
            var suffix = reportLeftovers ? "; the discarded new site could not be deleted: " + string.Join(", ", leftovers) : "";
            if (notRestored.Count > 0)
                throw new SwapRestoreException(failure.Message + "; the previous output could not be restored for " + string.Join(", ", notRestored) + suffix, failure);
            if (reportLeftovers)
                throw new IOException(failure.Message + suffix, failure);
            throw;
        }
        // Every new site is live, so a parked old copy that cannot be deleted (for any reason) is only a leftover.
        foreach (var (_, aside) in parked)
        {
            try { delete(aside); } catch (Exception) { }
        }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    internal static string Display(string root, string path)
    {
        var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? path : rel;
    }

    // ---- manifest validation ----

    private static List<ApiPageBody>? LoadApi(string xmlPath, string root, ErrorList errors)
    {
        var shown = Display(root, xmlPath);
        if (!File.Exists(xmlPath))
        {
            errors.Add(new BuildError(shown, 0, $"XML doc file not found: {xmlPath} (build the service so MimVnaRetrieval.xml is next to DocsBuilder.dll, or pass --xml)"));
            return null;
        }
        try
        {
            var api = ApiReference.Load(xmlPath);
            foreach (var p in api.Problems) errors.Add(new BuildError(shown, 0, p));
            // Problems such as two types sharing a page file make rendering meaningless (and its checks assume unique file names).
            if (api.Problems.Count > 0) return null;
            var problems = new List<(string File, string Message)>();
            var pages = ApiRenderer.RenderAll(api, problems);
            foreach (var (file, message) in problems) errors.Add(new BuildError(file, 0, message));
            return pages;
        }
        catch (ApiDocException ex)
        {
            errors.Add(new BuildError(shown, ex.Line, ex.Message));
            return null;
        }
    }

    private static void Validate(SiteManifest m, string root, string manifestName, ErrorList errors, bool reserveApi)
    {
        var outputs = SiteManifest.SiteNames.ToDictionary(s => s, _ => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        var pageSources = SiteManifest.SiteNames.ToDictionary(s => s, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        void Err(int line, string msg) => errors.Add(new BuildError(manifestName, line, msg));

        void Claim(IEnumerable<string> sites, string output, string what)
        {
            foreach (var s in sites)
            {
                if (reserveApi && s == "staff" && output.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
                    Err(m.LineOf(output, 1), $"output path '{output}' is inside the reserved api/ folder of the staff site (generated API reference)");
                if (outputs[s].TryGetValue(output, out var first))
                    Err(m.LineOf(output, 1), $"duplicate output path '{output}' in the {s} site ({what} and {first})");
                else outputs[s][output] = what;
            }
        }

        foreach (var p in m.Pages)
        {
            var src = p.Source;
            var line = m.LineOf(src);
            var norm = SitePaths.NormalizeUnderRoot(root, src ?? "");
            if (string.IsNullOrWhiteSpace(src) || norm == null) { Err(line, $"page source '{src}' is not a path inside the repository"); continue; }
            p.Source = norm;
            if (!File.Exists(Path.Combine(root, norm))) Err(line, $"page source '{norm}' not found");
            if (string.IsNullOrWhiteSpace(p.Title)) Err(line, $"page '{norm}' has no title");
            p.Section ??= "";
            var sites = CheckSites(p.Sites, line, $"page '{norm}'", Err);
            var output = CheckSitePath(p.Output, true, line, $"page '{norm}'", Err);
            if (output == null) continue;
            p.Output = output;
            foreach (var s in sites)
                if (!pageSources[s].Add(norm)) Err(line, $"page source '{norm}' is listed twice for the {s} site");
            Claim(sites, output, $"page '{norm}'");
        }

        foreach (var c in m.Copies)
        {
            var src = c.Source;
            var line = m.LineOf(src);
            var norm = SitePaths.NormalizeUnderRoot(root, src ?? "");
            if (string.IsNullOrWhiteSpace(src) || norm == null) { Err(line, $"copy source '{src}' is not a path inside the repository"); continue; }
            c.Source = norm;
            if (!File.Exists(Path.Combine(root, norm))) Err(line, $"copy source '{norm}' not found");
            var sites = CheckSites(c.Sites, line, $"copy '{norm}'", Err);
            var target = CheckSitePath(c.Target, false, line, $"copy '{norm}'", Err);
            if (target == null) continue;
            c.Target = target;
            Claim(sites, target, $"copy '{norm}'");
        }
    }

    private static List<string> CheckSites(List<string> sites, int line, string what, Action<int, string> err)
    {
        var ok = new List<string>();
        if (sites.Count == 0) err(line, $"{what} lists no sites (use \"user\" and/or \"staff\")");
        foreach (var s in sites)
        {
            if (!SiteManifest.SiteNames.Contains(s)) err(line, $"{what} names unknown site '{s}' (use \"user\" or \"staff\")");
            else if (!ok.Contains(s)) ok.Add(s);
        }
        return ok;
    }

    private static string? CheckSitePath(string? path, bool html, int line, string what, Action<int, string> err)
    {
        if (string.IsNullOrWhiteSpace(path)) { err(line, $"{what} has no output path"); return null; }
        var p = path.Replace('\\', '/');
        var segs = p.Split('/');
        if (p.StartsWith('/') || Path.IsPathRooted(p) || segs.Any(s => s is ".." or "." or ""))
        {
            err(line, $"{what}: output path '{path}' must be relative, inside the site, with no '..' or empty segments");
            return null;
        }
        if (segs.Any(s => s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) { err(line, $"{what}: output path '{path}' has invalid characters"); return null; }
        if (p.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)) { err(line, $"{what}: output path '{path}' is inside the reserved assets/ folder"); return null; }
        if (html && !p.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) { err(line, $"{what}: page output path '{path}' must end in .html"); return null; }
        return p;
    }

    // ---- shared assets ----

    internal sealed record AssetSet(string BrandingDir, string MermaidFile);

    private static AssetSet FindAssets(string root, ErrorList errors)
    {
        var branding = Path.Combine(root, "docs", "branding");
        var mermaid = Path.Combine(root, "docs", "vendor", "mermaid", "mermaid.min.js");
        foreach (var f in SiteJob.BrandingFiles)
            if (!File.Exists(Path.Combine(branding, f))) errors.Add(new BuildError(Display(root, Path.Combine(branding, f)), 0, $"required branding asset {f} not found"));
        if (!Directory.Exists(Path.Combine(branding, "fonts"))) errors.Add(new BuildError("docs/branding/fonts", 0, "required branding fonts folder not found"));
        if (!File.Exists(mermaid)) errors.Add(new BuildError(Display(root, mermaid), 0, "required Mermaid file not found"));
        return new AssetSet(branding, mermaid);
    }

    /// <summary>Builds one site folder.</summary>
    private sealed class SiteJob
    {
        public static readonly string[] BrandingFiles = { "docs.css", "osu-navbar.svg", "osu-horiz-gray.svg", "favicon.ico" };

        private static readonly Regex Scheme = new(@"^[A-Za-z][A-Za-z0-9+.\-]+:", RegexOptions.Compiled);
        private static readonly Regex Tag = new(@"<([A-Za-z][\w-]*)\b([^>]*)>", RegexOptions.Compiled);
        private static readonly Regex ExtSrc = new(@"\b(src|poster|data|background)\s*=\s*[""']?\s*(?:https?:)?//", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // srcset and imagesrcset list several candidates; any of them may be external.
        private static readonly Regex ExtSrcset = new(@"\b(?:image)?srcset\s*=\s*(?:""[^""]*(?:https?:)?//|'[^']*(?:https?:)?//|(?:https?:)?//)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ExtHref = new(@"\bhref\s*=\s*[""']?\s*(https?:)?//", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ExtUrl = new(@"url\(\s*[""']?\s*(https?:)?//", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex Module = new(@"\btype\s*=\s*[""']?\s*module\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex StyleBlock = new(@"<style\b[^>]*>(.*?)</style>", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
        private static readonly Regex Import = new(@"@import\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // Raw HTML (HtmlInline/HtmlBlock text only): anchors and links. A start tag's attribute text may hold quoted values
        // with '>' in them. Attributes are read one after another, so text inside a quoted value (title="id=x") is never
        // taken for an attribute, and data-id, xlink:href and the like are names of their own.
        private static readonly Regex RawTag = new(@"<([A-Za-z][A-Za-z0-9:\-]*)((?:[^>""']|""[^""]*""|'[^']*')*)>", RegexOptions.Compiled);
        private static readonly Regex RawAttribute = new(@"([^\s""'>/=]+)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'=<>`]+)))?", RegexOptions.Compiled);

        private sealed class Parsed
        {
            public required PageEntry Page { get; init; }
            public required MarkdownDocument Doc { get; init; }
            public HashSet<string> Ids { get; } = new(StringComparer.Ordinal);
        }

        private const int ApiNavOrder = 100000;

        private readonly List<ApiPageBody>? _api;
        private readonly string _site, _root, _footer;
        private readonly SiteManifest _manifest;
        private readonly AssetSet _assets;
        private readonly ErrorList _errors;

        public SiteJob(string site, string root, SiteManifest manifest, object assets, string footer, ErrorList errors, List<ApiPageBody>? api)
        {
            _api = api;
            _site = site; _root = root; _manifest = manifest; _assets = (AssetSet)assets; _footer = footer; _errors = errors;
        }

        public int Build(string siteDir)
        {
            Directory.CreateDirectory(siteDir);
            CopyAssets(siteDir);

            var pages = _manifest.Pages.Where(p => p.Sites.Contains(_site)).ToList();
            var copies = _manifest.Copies.Where(c => c.Sites.Contains(_site)).ToList();
            var bySource = new Dictionary<string, Parsed>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pages)
            {
                var text = File.ReadAllText(Path.Combine(_root, p.Source));
                var doc = Markdown.Parse(text, Pipeline);
                var parsed = new Parsed { Page = p, Doc = doc };
                foreach (var obj in doc.Descendants())
                    if (obj.TryGetAttributes()?.Id is { Length: > 0 } id) parsed.Ids.Add(id);
                // Raw HTML anchors count too, as a browser sees them: id on any tag, name on <a> only. Markdown links may
                // target them as well as raw ones (the page has one id set).
                foreach (var (raw, _) in RawHtml(doc))
                    foreach (var (tag, _, attrs) in RawTags(raw))
                    {
                        if (attrs.TryGetValue("id", out var rawId) && rawId.Length > 0) parsed.Ids.Add(rawId);
                        if (tag == "a" && attrs.TryGetValue("name", out var rawName) && rawName.Length > 0) parsed.Ids.Add(rawName);
                    }
                bySource[p.Source] = parsed;
            }
            var copiesBySource = copies.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var nav = pages.Select(p => new NavItem(p.Title, p.Output, p.Section, p.Order)).ToList();
            if (_api != null) nav.Add(new NavItem("API reference", ApiReference.IndexOutput, "Reference", ApiNavOrder));

            foreach (var pr in bySource.Values)
            {
                RewriteLinks(pr, bySource, copiesBySource);
                var html = RenderPage(pr, nav);
                CheckNoExternalResources(pr.Page.Source, html);
                var dest = Path.Combine(siteDir, pr.Page.Output.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllText(dest, html, Utf8);
            }
            if (_api != null)
                foreach (var p in _api)
                {
                    var html = PageTemplate.Render(p.Title, p.Output, p.Body, nav, p.Toc, false, _footer);
                    CheckNoExternalResources(p.Output, html);
                    var dest = Path.Combine(siteDir, p.Output.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllText(dest, html, Utf8);
                }
            foreach (var c in copies)
            {
                var dest = Path.Combine(siteDir, c.Target.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(Path.Combine(_root, c.Source), dest, true);
            }
            return pages.Count;
        }

        private void CopyAssets(string siteDir)
        {
            var assets = Path.Combine(siteDir, "assets");
            Directory.CreateDirectory(assets);
            foreach (var f in BrandingFiles) File.Copy(Path.Combine(_assets.BrandingDir, f), Path.Combine(assets, f));
            CopyDir(Path.Combine(_assets.BrandingDir, "fonts"), Path.Combine(assets, "fonts"));
            File.Copy(_assets.MermaidFile, Path.Combine(assets, "mermaid.min.js"));
        }

        private static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }

        // ---- links ----

        private void RewriteLinks(Parsed cur, Dictionary<string, Parsed> pages, Dictionary<string, CopyEntry> copies)
        {
            var source = cur.Page.Source;
            var baseDir = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(_root, source)))!;
            CheckRawHtmlLinks(cur);
            foreach (var link in cur.Doc.Descendants<LinkInline>().ToList())
            {
                var url = link.Url;
                if (string.IsNullOrEmpty(url)) continue;
                var line = Math.Max(link.Line, 0) + 1;
                void Err(string msg) => _errors.Add(new BuildError(source, line, msg));

                if (url[0] == '#')
                {
                    if (url.Length > 1 && !cur.Ids.Contains(Unescape(url[1..])))
                        Err($"anchor '{url}' not found in {source}");
                    continue;
                }
                if (Scheme.IsMatch(url))
                {
                    var scheme = url[..url.IndexOf(':')].ToLowerInvariant();
                    if (scheme is not ("http" or "https" or "mailto")) Err($"unsupported link scheme '{scheme}:' in '{url}'");
                    else if (link.IsImage) Err($"external image '{url}' is not allowed (the sites are offline)");
                    continue;
                }

                var hash = url.IndexOf('#');
                var pathPart = hash < 0 ? url : url[..hash];
                var frag = hash < 0 ? "" : url[(hash + 1)..];
                var q = pathPart.IndexOf('?');
                if (q >= 0) pathPart = pathPart[..q];
                var target = SitePaths.Resolve(_root, baseDir, Unescape(pathPart));
                var fragSuffix = frag.Length > 0 ? "#" + frag : "";

                if (target != null && pages.TryGetValue(target, out var tp))
                {
                    if (link.IsImage) { Err($"image '{url}' points at a page; images must be copied files"); continue; }
                    if (frag.Length > 0 && !tp.Ids.Contains(Unescape(frag))) { Err($"anchor '#{frag}' not found in {target}"); continue; }
                    link.Url = SitePaths.Relative(cur.Page.Output, tp.Page.Output) + fragSuffix;
                }
                else if (target != null && copies.TryGetValue(target, out var cp))
                {
                    link.Url = SitePaths.Relative(cur.Page.Output, cp.Target) + fragSuffix;
                }
                else if (TryApiTarget(Unescape(pathPart), out var apiOutput))
                {
                    if (link.IsImage) { Err($"image '{url}' points at an API page; images must be copied files"); continue; }
                    var apiPage = _api?.FirstOrDefault(a => a.Output == apiOutput);
                    if (apiPage == null) Err($"API page '{apiOutput}' not found in the API reference");
                    else if (frag.Length > 0 && !apiPage.Ids.Contains(Unescape(frag))) Err($"anchor '#{frag}' not found in {apiOutput}");
                    else link.Url = SitePaths.Relative(cur.Page.Output, apiOutput) + fragSuffix;
                }
                else
                {
                    var shown = target ?? pathPart;
                    var exists = target != null && File.Exists(Path.Combine(_root, target));
                    Err($"link to {shown} is not in the {_site} site" + (exists ? "" : " (the file does not exist)"));
                }
            }
        }

        /// <summary>Raw HTML in a page: the text of every HtmlInline and HtmlBlock node (code spans and code blocks are not HTML nodes) and its first line.</summary>
        private static IEnumerable<(string Text, int Line)> RawHtml(MarkdownDocument doc)
        {
            foreach (var node in doc.Descendants())
            {
                if (node is HtmlInline inline) yield return (inline.Tag, Math.Max(inline.Line, 0) + 1);
                else if (node is HtmlBlock block) yield return (block.Lines.ToString(), Math.Max(block.Line, 0) + 1);
            }
        }

        /// <summary>
        /// The start tags in a piece of raw HTML: lower-case tag name, index in <paramref name="raw"/>, and attributes
        /// (names compared ignoring case, the first of a repeated name wins as in HTML, a bare attribute has the value "").
        /// </summary>
        private static IEnumerable<(string Tag, int Index, Dictionary<string, string> Attrs)> RawTags(string raw)
        {
            foreach (Match tag in RawTag.Matches(raw))
            {
                var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match a in RawAttribute.Matches(tag.Groups[2].Value))
                {
                    var value = a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Value;
                    attrs.TryAdd(a.Groups[1].Value, value);
                }
                yield return (tag.Groups[1].Value.ToLowerInvariant(), tag.Index, attrs);
            }
        }

        /// <summary>
        /// Links written as raw HTML (<c>&lt;a href&gt;</c> and <c>&lt;area href&gt;</c>) are not rewritten, so only same-page
        /// anchors (which need no rewriting) and http/https/mailto links are allowed; anything else relative must use Markdown
        /// link syntax.
        /// </summary>
        private void CheckRawHtmlLinks(Parsed cur)
        {
            var source = cur.Page.Source;
            foreach (var (raw, firstLine) in RawHtml(cur.Doc))
                foreach (var (tag, index, attrs) in RawTags(raw))
                {
                    if (tag is not ("a" or "area") || !attrs.TryGetValue("href", out var rawUrl)) continue;
                    var url = rawUrl.Trim();
                    if (url.Length == 0) continue;
                    var line = firstLine + raw.AsSpan(0, index).Count('\n');
                    void Err(string msg) => _errors.Add(new BuildError(source, line, msg));

                    if (url[0] == '#')
                    {
                        if (url.Length > 1 && !cur.Ids.Contains(Unescape(url[1..]))) Err($"anchor '{url}' not found in {source}");
                    }
                    else if (url.StartsWith("//", StringComparison.Ordinal)) Err($"protocol-relative link '{url}' does not work when the site is opened from disk; write it with https: (or http:)");
                    else if (Scheme.IsMatch(url))
                    {
                        var scheme = url[..url.IndexOf(':')].ToLowerInvariant();
                        if (scheme is not ("http" or "https" or "mailto")) Err($"unsupported link scheme '{scheme}:' in '{url}'");
                    }
                    else Err($"raw HTML link '{url}' is not rewritten and would not work in the built site; use Markdown link syntax ([text]({url})) instead");
                }
        }

        /// <summary>
        /// A link written as <c>api/Name.html</c> (any leading <c>./</c> or <c>../</c> is ignored, so <c>../api/X.html</c> works from docs/guide)
        /// names a generated API page. Only the staff site has them; on the user site this stays an ordinary "not in the site" error.
        /// </summary>
        private bool TryApiTarget(string path, out string output)
        {
            output = "";
            if (_api == null) return false;
            var segs = path.Replace('\\', '/').Split('/').SkipWhile(s => s is "." or "..").ToArray();
            if (segs.Length != 2 || segs[0] != "api" || !segs[1].EndsWith(".html", StringComparison.Ordinal)) return false;
            output = "api/" + segs[1];
            return true;
        }

        private static string Unescape(string s)
        {
            try { return Uri.UnescapeDataString(s); } catch (UriFormatException) { return s; }
        }

        // ---- rendering ----

        private string RenderPage(Parsed pr, List<NavItem> nav)
        {
            var doc = pr.Doc;
            var toc = doc.Descendants<HeadingBlock>()
                .Where(h => h.Level is 2 or 3 && h.TryGetAttributes()?.Id is { Length: > 0 })
                .Select(h => new TocItem(h.Level, h.TryGetAttributes()!.Id!, PlainText(h.Inline)))
                .ToList();
            var hasMermaid = doc.Descendants<FencedCodeBlock>().Any(MermaidExtension.IsMermaid);

            var writer = new StringWriter { NewLine = "\n" };
            var renderer = new HtmlRenderer(writer);
            Pipeline.Setup(renderer);
            renderer.Render(doc);
            return PageTemplate.Render(pr.Page.Title, pr.Page.Output, writer.ToString(), nav, toc, hasMermaid, _footer);
        }

        private static string PlainText(ContainerInline? inline)
        {
            if (inline == null) return "";
            var sb = new StringBuilder();
            foreach (var d in inline.Descendants())
            {
                if (d is LiteralInline lit) sb.Append(lit.Content.ToString());
                else if (d is CodeInline code) sb.Append(code.Content);
            }
            return sb.ToString();
        }

        // ---- offline guarantee ----

        private void CheckNoExternalResources(string source, string html)
        {
            void Err(string what) => _errors.Add(new BuildError(source, 0, $"generated page loads an external resource ({what}); only <a href> may point outside the site"));
            foreach (Match m in Tag.Matches(html))
            {
                var name = m.Groups[1].Value.ToLowerInvariant();
                var attrs = m.Groups[2].Value;
                var src = ExtSrc.Match(attrs);
                if (src.Success) Err($"<{name} {src.Groups[1].Value.ToLowerInvariant()}>");
                if (ExtSrcset.IsMatch(attrs)) Err($"<{name} srcset>");
                // Only links (<a>, <area>) may point outside; href on anything else (<link>, SVG <image>/<use>, xlink:href) loads content.
                if (name is not ("a" or "area") && ExtHref.IsMatch(attrs)) Err($"<{name} href>");
                if (name == "script" && Module.IsMatch(attrs)) Err("<script type=\"module\"> is not allowed");
                if (ExtUrl.IsMatch(attrs)) Err($"<{name}> url()");
            }
            foreach (Match m in StyleBlock.Matches(html))
            {
                if (ExtUrl.IsMatch(m.Groups[1].Value)) Err("<style> url()");
                if (Import.IsMatch(m.Groups[1].Value)) Err("<style> @import");
            }
        }
    }

    /// <summary>An error sink that drops exact duplicates (a page in both sites reports a broken anchor once).</summary>
    internal sealed class ErrorList
    {
        private readonly List<BuildError> _list;
        public ErrorList(List<BuildError> list) => _list = list;
        public void Add(BuildError e) { if (!_list.Contains(e)) _list.Add(e); }
    }
}
