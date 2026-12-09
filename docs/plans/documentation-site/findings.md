# Findings: documentation site (/dev run, feat/user-docs)

Spec: docs/specs/2026-12-04-documentation-site.md (REVIEWED). Plan: docs/plans/documentation-site/plan.json (13 tasks).
Goal: markdown guides (user + staff) -> offline HTML via tools/DocsBuilder (Markdig), OSU BUX branding, vendored
Mermaid 12.4.1 (only on pages with diagrams), XML docs on every public+internal member (enforced in task-07),
doc-coverage tests, install-service.ps1 -DocsDir deployment.

Rules for every task:
- No real PHI anywhere: MRNs are SYNTH0001-style, sample UIDs start 1.2.3.4.5.
- No non-comment change to src/ except MimVnaRetrieval.csproj doc properties.
- Build: dotnet build MimVnaRetrieval.sln. Test: dotnet test MimVnaRetrieval.sln.
- Append your findings under "## <task-id>" below (append only).

## task-01

Files: docs/branding/{README.md,docs.css,osu-navbar.svg,osu-horiz-gray.svg,favicon.ico}, docs/branding/fonts/{BuckeyeSans2-Regular,BuckeyeSans2-SemiBold,BuckeyeSans2-Bold,BuckeyeSerif2-Bold}.woff2, docs/vendor/mermaid/{mermaid.min.js,LICENSE,VERSION}, .gitattributes.

Decisions:
- Font family names are `BuckeyeSans` / `BuckeyeSerif` (no space), as BUX's own bux-webfonts2.css defines them. Stack: BuckeyeSans, system-ui, ... sans-serif.
- The navbar SVG uses scarlet plus gray (#666) fills, so .osu-navbar is a white bar with a gray bottom border (light theme). Use `<img>` inside `.osu-navbar` (img height 35px).
- docs.css class hooks for task-02: .osu-navbar, .site-header (.site-title/.site-subtitle), .layout, .sidebar (h2 group titles, ul/li/a, a[aria-current="page"] or .current), .content, .toc (.toc-title), .site-footer (.inner), pre.mermaid, blockquote.note/.warning/.important/.tip.
- Generated site layout assumed: assets/docs.css next to assets/fonts/ (copy docs/branding/fonts/ as-is).
- VERSION is a key: value file (version, tarball, integrity sha512, sha256). Read the `sha256:` line for the hash test.
- Tarball sha512 integrity matched the registry's dist.integrity. mermaid.min.js is an esbuild IIFE (`"use strict";var __esbuild_esm_mermaid_nm...`) ending with `globalThis["mermaid"] = ...default;`, no top-level import/export; it exposes window.mermaid.

Mermaid 12.4.1 mermaid.min.js SHA-256: 9b5293fd4b93ee841010d1089147c585d2a29a7f9605070d2a0d8d3c32f90820 (5757583 bytes).

Gotchas: .gitattributes -text keeps the 5.7 MB file byte-identical on checkout (no CRLF conversion on Windows). Download scratch lives outside the repo.

## task-13

Files: deploy/install-service.ps1, deploy/MimVnaInstall.psm1, tests/deploy/MimVnaInstall.Tests.ps1.

New parameter: `install-service.ps1 -DocsDir <artifacts\docs>` (optional string). `-SubmitterGroup` becomes required when `-DocsDir` is given.
- Validation `Assert-MimDocsArgs -DocsDir -SubmitterGroup` runs right after the `Assert-AccountResolves` block, before `Stop-Service` and any copy. It calls `Assert-MimDocsDir` (needs `user\index.html` and `staff\index.html`), then throws if `-SubmitterGroup` is empty.
- After the install-folder copy: `Publish-MimDocsFolder` deploys `user\` -> `"$DataRoot\Docs"` (with the submitter group) and `staff\` -> `"$InstallDir\docs"` (no submitter group).
- Without `-DocsDir`: `Write-Warning 'Docs were not deployed (no -DocsDir). ...'`, then continues.
- The SMB share stays manual (documented in the script help `.NOTES` step 5 and `.DESCRIPTION`).

Helpers in MimVnaInstall.psm1 (all exported): `Assert-MimDocsDir`, `Assert-MimDocsArgs`, `Get-MimDocsAclArguments`, `Invoke-MimIcacls` (runs icacls through `Invoke-Native`, so `$LASTEXITCODE` is checked), `Set-MimDocsFolderAcl`, `Publish-MimDocsFolder` (New-Item -Force, ACL, `Remove-Item '<dest>\*' -Recurse -Force`, `Copy-Item '<src>\*' -Recurse -Force`; folder itself is kept).

Exact icacls arguments (after the path), `(OI)(CI)` everywhere so copied files inherit:
- `DataRoot\Docs`: `/inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F <ServiceAccount>:(OI)(CI)R <SubmitterGroup>:(OI)(CI)RX`
- `InstallDir\docs`: `/inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F <ServiceAccount>:(OI)(CI)R` (no Users: inheritance removed and only these grants).

Tests: Pester 3.4.0 under Windows PowerShell 5.1 (the documented runner):
`powershell.exe -NoProfile -Command "Invoke-Pester -Path tests/deploy"` (34 pass). Under pwsh 7 the Pester 3 `Should Throw` assertions fail (5 failures, 3 of them in tests that predate task-13); use 5.1.
Gotchas: Pester 3 scopes a `Mock` to the enclosing Describe/Context (not the It), so conflicting mocks need separate Contexts. Mock scriptblocks run in module scope, so test-local variables are invisible; the order test uses the mock's own `$Path` and a `$global:` variable. No test runs real icacls or touches a real ACL.
## task-03

XML doc-ID builder and coverage checker. Not enforced yet (task-07 adds `WarningsAsErrors` and the full-assembly test).

Files:
- `src/MimVnaRetrieval/MimVnaRetrieval.csproj`: added only `<GenerateDocumentationFile>true</GenerateDocumentationFile>`. CS1591 stays a warning
  (385 warnings once enabled; build still exits 0).
- `tests/MimVnaRetrieval.Tests/XmlDocs/XmlDocCoverage.cs`: `internal static class XmlDocCoverage`, self-contained (BCL only), safe to
  compile-link into task-12's test project. API: `DocId(MemberInfo)`, `LoadDocEntries(path)` (id -> `XElement`, use `.Elements("param")`),
  `LoadDocIds(path)`, `FindUndocumented(Assembly, xmlPath, IEnumerable<Type>? onlyTypes = null)`, `TypesDeclaredIn(Assembly, files)`,
  `FindRepoRoot()`, `IsGeneratedName(name)`.
- `tests/MimVnaRetrieval.Tests/XmlDocs/{DocIdBuilderTests,XmlDocCoverageRuleTests,XmlDocSliceTests}.cs`, `SampleTypes.cs` (sample types),
  `SampleDocs.xml` (hand-written fixture, copied to output via a `<None Update ... CopyToOutputDirectory>` item in the TEST csproj).
- 40 new tests; solution total went from 96 to 136.

Decisions and gotchas:
- `MimVnaRetrieval.xml` reaches the test output folder through the ProjectReference by itself once `GenerateDocumentationFile` is on. No csproj
  item was needed for it. The checker loads it from `AppContext.BaseDirectory`.
- Roslyn marks every record-synthesized member `[CompilerGenerated]`: Equals, GetHashCode, ToString, PrintMembers, Deconstruct, `<Clone>$`,
  `EqualityContract`, `==`/`!=`, the copy constructor and the property accessors. So the attribute rule alone excludes them, and a hand-written
  override (no attribute) still counts. Verified against compiler output with a scratch project.
- Roslyn DOES emit an `M:...#ctor(...)` entry for a documented positional record (copy of the type's summary and `<param>` tags) and a `P:` entry
  for each documented `<param>`. The checker still requires the `<param name>` on the type for positional properties (the `P:` entry alone is not
  enough), and the primary constructor needs its `M:#ctor` entry like any other constructor. If the record type is documented, Roslyn writes both.
- A record is recognised by a `<Clone>$` method or a compiler-generated `PrintMembers`. "Positional" = property name equals a parameter name of a
  non-generated instance constructor of that record.
- The `Program` exclusion is by name (global namespace, type named `Program`, including its nested types). The test project can't declare its own
  global `Program` (CS0436 clash with the real one), so that rule is tested against the real assembly's `Program` type.
- The parameterless-constructor exclusion counts non-generated instance constructors; an explicit lone `public X() { }` with no entry is also
  excluded (the documented blind spot).
- Delegate types: only the type itself is checked (ctor/Invoke/BeginInvoke are runtime-provided). `TypesDeclaredIn` does not match `delegate`
  declarations; none exist in src today. Add them to the regex if one is introduced.
- `TypesDeclaredIn` matches declarations at a line start or after `{`/`}`/`;`, strips `/* */` comments first, and matches by name only. A nested
  type that shares a name with another type (e.g. a nested `Options`) pulls both into the slice. That over-includes, never under-includes.
- Explicit interface implementations of generic interfaces that mention a type parameter (`IEquatable<T>.Equals` in a generic class) get a doc ID
  that differs from the compiler's. They are private, so they are never counted, but a documented one would show up in the round-trip test
  (`Every_entry_the_compiler_wrote_for_the_real_assembly_maps_back_to_a_member`). None exist today.
- Doc IDs were verified against the compiler by compiling `SampleTypes.cs` with `GenerateDocumentationFile` in a scratch project: all 31 entries
  for `DocIdSample<T>`/`DocIdPlain` matched the builder's IDs. The round-trip test keeps checking the real assembly on every run, so tasks 04-06
  will see a failure there if an ID is ever built wrongly.
- An offender line is `<doc ID> - <reason>`. Paste the ID to find the member.

How tasks 04-06 run the slice test (from the repo root; the env var is read by the test process):

    XMLDOC_SLICE=Mim.cs,Repository.cs dotnet test MimVnaRetrieval.sln --filter XmlDocSlice

Names are files under `src/MimVnaRetrieval/`, comma-separated. Unset (or empty) the test passes trivially. It fails listing the offenders and
the count. Rebuild is automatic; the XML is regenerated on build, so edit the comments, rerun, and the list shrinks.

Sanity check (not committed): `XMLDOC_SLICE=SingleInstanceGuard.cs` fails with 3 offenders (`#ctor`, `DisposeAsync`, `EnsureHeldAsync`); with the
variable unset the test passes.

Undocumented members per source file at the end of task-03 (full run, 388 in total; counts include types, internal members, records' ctor and
`<param>` gaps):

| File | Offenders |
|---|---|
| Repository.cs | 187 |
| Mim.cs | 93 |
| JobFile.cs | 45 |
| Options.cs | 28 |
| SelectionEngine.cs | 12 |
| Orchestrator.cs | 5 |
| Security.cs | 4 |
| OptionsValidation.cs | 3 |
| SingleInstanceGuard.cs | 3 |
| Cli.cs | 2 |
| IntakeWorker.cs | 2 |
| Program.cs (`ServiceSetup`) | 2 |
| ResultWriter.cs | 2 |
| JobFileArchive.cs | 0 |
| RepeatedFailureLog.cs | 0 |

Note for slices: `JobFile.cs` also declares `ManifestRow`/`JobDefinition`/`JobParseResult` and nested `PlannedRetrieval`; `Repository.cs`
declares `NewRetrieval`/`NewCopy`/`ResultRow`; `Program.cs` declares `ServiceSetup` (the global `Program` type is exempt).

## task-09

Files: docs/guide/{index,submitter-guide,examples,results,faq,how-it-works}.md, docs/templates/job-template.csv, examples/{closest-mr-study,all-ct-in-window,multi-reference-patient}.mimjob (new), examples/brain-mri-pilot.mimjob (SYNTH MRNs, receiver comment reworded; `--owner=your-username` was already a placeholder).

Verification: built the CLI and ran `validate` (no `--resolve`, so no MIM/SQL needed) with the repo appsettings.json on all four examples and on the template with placeholders substituted (Temp Patient List, MR, 15, CLOSEST_STUDY, ...): all VALID. Throwaway python scripts (not committed) checked: every KnownDirectives entry, ResultWriter header column, JobStatus/RequestStatus and SelectionEngine reason literal is a backticked first table cell; relative links and anchors resolve; no 7+ digit runs, no non-1.2.3.4.5 UIDs, no MIM-SERVER, GUID, DOMAIN\account.

Template placeholders (task-11 substitution table must cover): `<job-name>`, `<your-username>`, `<irb-or-project-number>`, `<short-description>`, `<destination-patient-list>`, `<modalities>`, `<days>`, `<selection-rule>`, `<terms-separated-by-semicolons>`, `<reject-or-skip>`. Rows use ROW-001/ROW-002 with SYNTH0001/SYNTH0002.

README-vs-code discrepancies (code wins in the guides):
- Intake timing: README says a file is taken "once it has stopped changing (about 30 seconds)". Code defaults: FilePollSeconds=15, FileStableSeconds=10, so about 15-30 s. FAQ says that.
- `--on-row-error=skip`: README says bad rows are "skipped and reported". Code only adds them to `Warnings` (audited as JOB_WARNING, shown in the .errors.txt only if the file is rejected for another reason) and skipped rows never appear in requests.csv. Guide says so.
- `--staging-ae` default: README table says "MIM-RECEIVER receiver"; code default is the DefaultStagingAe GUID. User pages say "server default" for all three location directives.
- Rejected report name: README says `<file>.errors.txt`; the file is taken from Processing, so its name starts with the `yyyyMMdd-HHmmss_` prefix.
- requests.csv `matched_studies`/`selected_series` are 0 (not blank) for NO_MATCH and REVIEW_REQUIRED; blank only when selection never ran (failed or cancelled retrieval). README is silent.
- series.csv lists only series inside the request's own window (plus NO_STUDY_DATE series), not "every series MIM returned".
- README says a window is merged up to 120 days; that is MaxMergedWindowDays (setting), matching code. Row limit 2,000 and MaxWindowDays 90 are settings; the guide says "by default".

Rejection fragments (written in backticks in faq.md; interpolated values shown as ...):
- Decode: `The file is larger than` ... `MB.`; `The file is saved as UTF-16 (Unicode). Save it as 'CSV UTF-8' or UTF-8 text and submit it again.`; `The file is not valid UTF-8 (it looks like ANSI/Windows-1252). Save it as 'CSV UTF-8' or UTF-8 text and submit it again.`
- Structure: `the first non-blank line must be '#!MIMJOB v1'.`; `File is empty or missing the '#!MIMJOB v1' line.`; `No data section found. Add a CSV header line after the #MIM directives.`; `The data section contains no valid rows.`; `The job has` ... `rows; the limit is` ... `Split it into smaller jobs.`
- Directives: `#MIM directives must appear before the CSV header.`; `looks like a directive but is not written '#MIM --key=value' (one space after #MIM).`; `directives must look like '#MIM --key=value'.`; `unknown directive` ...; `appears more than once`; `Missing required directive` ...; `--job-name may contain only letters, digits, '.', '_' and '-' (max 64).`; `--owner is longer than 128 characters.`; `--description is longer than 512 characters.`; `--protocol is longer than 64 characters.`; `is not on this server's allow-list`; `no allowed values are configured on this server`; `--destination must be different from the staging list.`; `--final-op must be COPY or MOVE.`; `--final-op=MOVE is disabled on this server (it deletes the series from the staging list).`; `--final-op=MOVE is never allowed from the clinical list` ...; `--window-days must be a whole number from 0 to` ...; `--modalities:` ... `is not a DICOM modality code.`; `--exclude-series:` ... `is longer than 64 characters.`; `--selection must be one of` ...; `--on-row-error must be 'reject' or 'skip'.`; `--max-concurrent must be a whole number of at least 1.`
- Locations (LocationResolver.Resolve): `location named` ... `is available to MIM Assistant.`; `locations (` ... `use the uniqueId instead.`
- Header/rows: `duplicate column(s):` ...; `required column` ... `is missing.`; `unknown column` ... `Allowed:` ...; `expected` ... `fields, found` ...; `unterminated quoted field (values may not span lines)`; `request_id` ... `must be 1-64 letters, digits, '.', '_' or '-'`; `request_id` ... `is duplicated`; `mrn must be 1-32 letters/digits (check for spreadsheet formatting such as 9.07953E+08)`; `reference_date` ... `must be yyyy-MM-dd`; `reference_date is in the future`; `is before 1900-01-01; check for a typo`; `study_description_contains is longer than 128 characters`; `comment is longer than 256 characters`
- Warnings: `Skipped` ...; `contains '#'. Inline comments are not supported; the text is used as part of the term.`; `exceeds the server limit;` ... `will be used.`
- IntakeWorker literals: `Internal error while processing this file`; `The file is larger than` (same as Decode); `An identical file was already submitted as job` ... `Change the file (e.g. --job-name) to run it again.`
- Review/failure messages also quoted (not rejections): the three SelectionEngine review messages, `No eligible series in the window after filters.`, `VNA retrieval failed:`, `copy transfers failed:`, `Submission outcome unknown after`, `The MIM job may still be running; verify in MIM before resubmitting.`, `Selected series were not found in the staging list.`, `Retrieval cancelled.`

Open doubts:
- **Excel pads directive lines with commas.** Verified with the CLI: `#MIM --job-name=A,,,,` and `--destination=Research Data,,,,` are rejected (job name invalid, not on allow-list); the format line would fail the same way. Excel's CSV save adds trailing commas to short lines (from knowledge, not tested here). The guide steers people to a text editor or to Excel for the table only, and tells whole-template Excel users to strip commas in Notepad. A parser change (strip trailing commas on `#` lines) would remove the trap but is out of scope (no src changes).
- Fragment boundaries for interpolated messages are my choice; task-11's fragment table should match faq.md or adjust the docs (not weaken the test). `no allowed values are configured on this server` omits the `(Service:Allowed... in appsettings.json)` tail on purpose (staff detail).
- The guides say the staging list is a "shared MIM patient list that staff look after" and never name it (default is the clinical list); the clinical-list exposure of the whole retrieved window is stated generically. Reviewers may want the name added to the user pages.
- Timings are derived from defaults (FilePollSeconds 15, FileStableSeconds 10, EnginePollSeconds 30, stall 240/60 min, 8.5 min retrieval from the README test); the "well under an hour for one or two patients" and "large job may take more than a day" lines are estimates.
- The destination names `Temp Patient List` and `Research Data` in examples come from the repo appsettings.json; production allow-lists may differ.

## review-group-1
- Reviewed in two parts (task-01/03/13, then task-09) so wave-2 tasks could start; logged as a scheduling decision.
- Fixed by orchestrator: G1-1 (deploy wildcard paths could empty another folder; docs-leaf guard), G1-2 (/reset
  before grant so hand-added ACEs cannot survive), G1-6 wording; G1b-1 (CLOSEST_STUDY is one study across
  modalities), G1b-2 (Patient ID check cannot catch a wrong MRN), G1b-3..11 submitter doc accuracy.
- Deferred (to file in 2.9): G1-3 TypesDeclaredIn matches by name across the assembly; G1-4 positional-record
  detection uses any ctor / compiler-generated PrintMembers; G1-5 no doc-ID test against compiler output.
- Not fixed (out of scope, src change): Excel pads CSV lines with commas, so a directive saved by Excel fails
  parsing (submitter guide warns; parser could ignore trailing commas).
## task-04
- Mim.cs and Repository.cs fully documented (268 offenders -> 0; slice test passes). Comments checked against
  sql/001, sql/002 and docs/api/assistant.yaml. Existing BeginSubmitAsync comment corrected ("Returns false" -> the
  claim fails; the method returns Guid?).
- DEVIATION (orchestrator decision): the one-line `enum TransferOutcome { ... }` was split one member per line so
  each member can carry a summary. Layout only, member order unchanged; this is the only non-/// line in the diff.
- Multi-declarator status constants (JobStatus, RequestStatus, TransferStatus) share one summary per line that
  lists every value; the checker accepts it.
- Suspected issues seen while documenting (NOT fixed, out of scope; report to owner):
  - No status guard on CompleteJobAsync, SetRequestStatusAsync, the request update in SaveSelectionAsync,
    MarkCheckedAsync; CancelJobWorkAsync's job update can overwrite an already-completed job.
  - SaveSelectionAsync writes outcome.Message untruncated into NVARCHAR(1024) (SetRequestStatusAsync truncates
    to 1000): a long selection message could fail the transaction.
  - CancelJobWorkAsync leaves UNKNOWN/SUBMITTED transfers running (documented behaviour, M-h).
  - GetRecentActivityAsync does not URL-escape status (fixed names today); IsMimJobIdKnownAsync LIKE unescaped.
  - CreateJobAsync takes windowDays and NewJob.WindowDays separately; nothing forces them to agree.
  - SELECT * into records that omit columns; MaxConcurrent enforced only for RETRIEVE transfers.
## task-02

Files: tools/DocsBuilder/{DocsBuilder.csproj,Program.cs,Cli.cs,SiteBuilder.cs,Manifest.cs,PageTemplate.cs,MermaidExtension.cs,SitePaths.cs,RootLocator.cs,GitInfo.cs,BuildOptions.cs,BuildResult.cs,README.md}, tests/DocsBuilder.Tests/ (64 tests), MimVnaRetrieval.sln (new 'tools' folder for DocsBuilder, test project in 'tests'), .gitignore (`artifacts/`). Solution total went from 136 to 200 tests.

New dependency: Markdig 1.6.0 (tools project only; the service does not reference it). The task text said "latest stable 0.x", but NuGet's latest stable is 1.6.0 (1.x exists), so I pinned that. Pipeline: `UseAdvancedExtensions()` plus a small `MermaidExtension`.

Manifest schema (full text in tools/DocsBuilder/README.md): `{ "pages": [{source, output, title, section, order, sites:["user","staff"]}], "copies": [{source, sites:[...], target}] }`. Copies also accept `"site": "staff"` as shorthand. Paths are repo-root relative (forward slashes); `output`/`target` are site-relative, no `..`, not under `assets/`; page outputs must end in `.html`. Copies are single files only (no globs): task-12 must list every example and the template. Sidebar groups = `section`, groups ordered by their lowest `order`, pages by `order` then title.

Link rules:
- Targets resolve relative to the SOURCE file's folder, then are matched to a page source or copy source of the SAME site (so `../examples/x.mimjob` from docs/guide/ is the copy `examples/x.mimjob`; `../../x` from docs/guide/ leaves the repo and is an error).
- Page link -> relative path to its `output` + original `#fragment`; copy link -> relative path to `target` (fragment kept, unchecked).
- Fragments must be heading ids in the target page (auto-ids or `{#id}`), case-sensitive. `#x` alone is checked against the current page.
- http/https/mailto left alone (links only; external images are errors); any other scheme is an error; relative images must be copied files.
- Error text: `link to <repo-relative path> is not in the <user|staff> site` (plus "(the file does not exist)" when the file is missing), `anchor '#x' not found in <repo path>`. Printed `file:line: message`; File is the Markdown source (or `docs/guide/site.json` with a line for manifest problems).
- After rendering, each page is scanned (tag-aware) for external `src`, `<link href>`, `url()`, `@import` and `<script type=module>`; any hit fails the build (File = the source page, line 0). Raw HTML in Markdown is therefore allowed but checked.

CLI: `dotnet run --project tools/DocsBuilder -- --out <dir> [--root <dir>] [--manifest <path>]` (also `--opt=value`). Exit 0 / 1 (build errors, stderr) / 2 (bad args). Library entry points for tests and task-08: `SiteBuilder.Build(BuildOptions)` returns `BuildResult` (Errors, Success, PagesPerSite, Commit, Root); `Cli.Run(args, stdout, stderr, cwd)`; `RootLocator.Find(dir)`. BuildOptions has test seams: `StartDirectory` (base for relative paths and the root search), `GitExecutable`, `Now`.

Verified on real content (not committed): a scratch manifest over docs/guide/*.md plus the examples and template, built with the real branding and Mermaid: 6 pages per site, every link and anchor in the task-09 guides resolved on the first try (Markdig auto-ids matched the anchors the guides use).

Behaviour notes and gotchas:
- Output swap: build goes to `<out>.tmp-<guid>` (a sibling of `<out>`); on success only `<out>/user` and `<out>/staff` are deleted and replaced, other files in `<out>` survive. On failure the temp folder is deleted and nothing else changes. Task-08 will add `<out>/staff/api` etc.: it must write into the same temp folder (or extend the build) before the swap, not into `<out>` afterwards, or the swap would delete it.
- Errors are de-duplicated: a page in both sites reports a broken anchor once, but a cross-site link reports once per site named.
- The footer commit is `git rev-parse --short HEAD` in the root (5 s, any failure = "unknown commit"); a short sha must be hex. Date is local `yyyy-MM-dd`.
- The in-page contents box is emitted only when the page has at least one h2/h3 (it lists h2 and nests h3). Pages without them have no `.toc`.
- `UseAdvancedExtensions()` includes SmartyPants: `--` in prose OUTSIDE backticks becomes an en dash and straight quotes become curly. Inline code and fenced blocks are untouched. Keep CLI flags in backticks in the guides (task-09's already are).
- UseAdvancedExtensions also includes the Diagrams extension (renders mermaid as `<div class="mermaid">`); MermaidExtension replaces the code-block renderer, registered last, so `<pre class="mermaid">` wins. Do not reorder the pipeline.
- Mermaid text is HTML-escaped inside `<pre class="mermaid">`; the browser decodes it for Mermaid. Pages without a mermaid fence contain no "mermaid" text at all.
- `mermaid.min.js` (5.7 MB) is copied into BOTH sites' assets/ always (the page only loads it when it has a diagram), so each site is about 5.8 MB.
- `Markdown.Parse` is run once per page per site; `LinkInline.Line` is zero-based (the tool adds 1).
- Test fixtures use the real docs/branding and a stub mermaid.min.js (one test copies the real file). Tests find the real repo by walking up from the test binary to MimVnaRetrieval.sln.
- Tooling note for later tasks: in this environment's bash tool, doubled backslashes in heredocs/python are collapsed; write C# or regex files containing backslashes with the Write/Edit tools.

## task-05
- Orchestrator.cs, IntakeWorker.cs, SelectionEngine.cs, JobFile.cs, JobFileArchive.cs fully documented (task-03 count for these
  five files was 64 offenders -> 0; slice test, full build (no CS1570-1574/CS1591 for these files) and the 136-test suite pass).
  Diff is /// lines only. No enum in these files, so the one-member-per-line deviation was not needed (no layout change at all).
- Orchestrator class summary rewritten: the old text only listed the eight passes. It now documents pass order and the current
  reconciliation rule (adopt only if every listed series fits, not attached elsewhere, no other UNKNOWN transfer fits; otherwise
  hold off while possible > 0 and FAIL after the stall limit; resubmit only when nothing fits after ReconcileGraceMinutes, up to
  MaxSubmitAttempts). Matches README section 7.4.
- SelectionEngine: every reason code is listed on SeriesDecision.Reason and the order of checks on Select. Doc notes: series outside
  the request's window get no decision (so series.csv omits them); NO_STUDY_DATE series are listed but never trigger review.
- JobFile: every directive rule on the JobDefinition property it fills; row rules on JobRow; window merge rule on WindowPlanner.Plan
  (merge while next.Start <= current.End + 1 day and merged span in days <= maxMergedDays; a lone window is never split).
- Suspected issues seen (NOT fixed, out of scope; report to owner):
  - `--modalities=,` (or only separators) passes validation with zero modalities (verified with `validate`: VALID, 0 retrievals).
    Intake then creates requests with no retrievals; selection finds no series and every request ends NO_MATCH, silently.
    Fix would be an error when Modalities is empty after parsing.
  - The MOVE-from-clinical-list refusal compares `ClinicalStagingLists` with the --staging-list text as written. A job naming the
    clinical list by its uniqueId instead of its name is not caught (needs AllowMoveFromStaging = true and the GUID on
    AllowedStagingLists, so low risk). Comparing the resolved location would close it.
  - Row error text echoes request_id and the raw reference_date value (not the MRN). Submitters who put an MRN in request_id
    would see it in the Rejected report, which the whole submitter group can read.
  - RejectFile archives the original first, then writes the report. If the report write fails after the move, the file is gone
    from Processing with no report (RejectAfterFailure only retries when the move itself fails).
  - SelectionEngine: the identity check runs before the exclude and study-description filters, so a mismatching series that
    would have been excluded still sends the whole request to review (safe, but worth knowing). NO_STUDY_DATE series are
    dropped without any review flag.
  - WindowPlanner: PlannedRetrieval.Mrn is the spelling used in the first row of a case-insensitive group; the VNA filter is
    sent with that spelling.
## task-06
- Cli.cs, Options.cs, OptionsValidation.cs, ResultWriter.cs, Security.cs, SingleInstanceGuard.cs, RepeatedFailureLog.cs and Program.cs
  (`ServiceSetup` only; top-level statements untouched) are fully documented. Slice test offenders 44 -> 0 (Options 28, Security 4,
  OptionsValidation 3, SingleInstanceGuard 3, Cli 2, ServiceSetup 2, ResultWriter 2, RepeatedFailureLog 0 but param tags added). Build: no CS1570-1574 or
  CS1591 from these files. Full suite green (136 + 64 tests).
- DEVIATIONS: none. No enum split was needed; the diff contains only `///` lines (`git diff -w` and the `grep -v '///'` check print nothing).
  Existing `///` blocks on 16 members/types were replaced by fuller ones (their old text is kept inside the new text).
- Program.cs: the slice test covers `ServiceSetup` and `ServiceSetup.Configure` (both in `MimVnaRetrieval.xml`); the synthesized global `Program` did not confuse it.
- No production host name and no AE GUID appear in the comments. The `BaseUrl` code default is written as `https://<mim-server>:17443/mim/api/v1/assistant/`
  because the real default in `Options.cs` and `appsettings.json` contains a site host name; task-10 should keep the placeholder.
  `DefaultStagingAe` and `AllowedStagingAes` are described as "the default staging AE ID".

### Option reference for task-10 (code default = property initializer; appsettings = `src/MimVnaRetrieval/appsettings.json`)

`Service` section (`ServiceOptions`):

| Section:Key | Code default | appsettings value | Unit | Validation (OptionsValidation.cs) |
|---|---|---|---|---|
| Service:InboxPath | `D:\MimVnaRetrieval\Inbox` | same | path | set; five data folders distinct (full path, case-insensitive); folder must exist at startup (IntakeWorker throws otherwise) |
| Service:ProcessingPath | `D:\MimVnaRetrieval\Processing` | same | path | same as InboxPath |
| Service:CompletedPath | `D:\MimVnaRetrieval\Completed` | same | path | same as InboxPath |
| Service:RejectedPath | `D:\MimVnaRetrieval\Rejected` | same | path | same as InboxPath |
| Service:ArchivePath | `D:\MimVnaRetrieval\Archive` | same | path | same as InboxPath |
| Service:JobFileExtension | `.mimjob` | same | text | non-blank, starts with `.` |
| Service:FilePollSeconds | 15 | 15 | seconds | at least 1 |
| Service:FileStableSeconds | 10 | 10 | seconds | at least 0 |
| Service:EnginePollSeconds | 30 | 30 | seconds | at least 1 |
| Service:MaxConcurrentRetrievals | 1 | 1 | count | at least 1 |
| Service:MaxConcurrentCopies | 2 | 2 | count | at least 1 |
| Service:MaxWindowDays | 90 | 90 | days | 0 to 3650 |
| Service:MaxMergedWindowDays | 120 | 120 | days | at least 1 |
| Service:MaxRowsPerJob | 2000 | 2000 | count (rows) | at least 1 |
| Service:MaxSeriesPerCopyRequest | 1 | 1 | count (series) | at least 1 |
| Service:MaxSubmitAttempts | 3 | 3 | count | at least 1 |
| Service:ReconcileGraceMinutes | 10 | 10 | minutes | at least 1 |
| Service:CopyNoSeriesRetryMinutes | 5 | 5 | minutes | at least 1 |
| Service:RetrievalStallMinutes | 240 | 240 | minutes | at least 1 |
| Service:CopyStallMinutes | 60 | 60 | minutes | at least 1 |
| Service:DefaultSource | `OSU_RAD` | `OSU_RAD` | MIM name | none (the resulting job is checked against AllowedSources) |
| Service:DefaultStagingAe | built-in AE ID | same | MIM unique ID | none (checked against AllowedStagingAes) |
| Service:DefaultStagingList | `Clinical` | `Clinical` | MIM name | none (checked against AllowedStagingLists) |
| Service:AllowedSources | empty list | `["OSU_RAD"]` | list of names/IDs | at least one non-blank entry |
| Service:AllowedStagingAes | empty list | `[<default staging AE ID>]` | list of names/IDs | at least one non-blank entry |
| Service:AllowedStagingLists | empty list | `["Clinical"]` | list of names/IDs | at least one non-blank entry |
| Service:AllowedDestinations | empty list | `["Research", "Research Data", "Temp Patient List"]` | list of names/IDs | at least one non-blank entry |
| Service:AllowMoveFromStaging | false | false | on/off | none |
| Service:ClinicalStagingLists | `["Clinical"]` | `["Clinical"]` | list of names | none |

`MimApi` section (`MimApiOptions`):

| Section:Key | Code default | appsettings value | Unit | Validation |
|---|---|---|---|---|
| MimApi:BaseUrl | `https://<mim-server>:17443/mim/api/v1/assistant/` (site host) | same | URL | absolute https URL |
| MimApi:TokenFile | `D:\MimVnaRetrieval\Secrets\mim-assistant-token.bin` | same | path | non-blank |
| MimApi:RequestTimeoutSeconds | 180 | 180 | seconds | at least 1 |
| MimApi:HttpTimeoutSeconds | 240 | 240 | seconds | strictly greater than RequestTimeoutSeconds |
| MimApi:TrustedCertificateThumbprint | null (none) | `""` (none) | hex thumbprint | when non-blank: 64 hex (SHA-256) or 40 hex (SHA-1), spaces/colons ignored |
| MimApi:LocationCacheMinutes | 30 | 30 | minutes | at least 0 (0 = reload on every use) |

Other behaviour worth quoting in the guides:
- Service stop waits `MimApi:HttpTimeoutSeconds + 30` seconds (host ShutdownTimeout).
- CLI exit codes: 0 ok; 1 problem reported (invalid job file, job not found or not active, bad usage, token not saved); 2 unhandled error. SQL is needed
  only by `status` and `cancel`; MIM (and the token file) only by `locations` and `validate --resolve`; `protect-token` needs neither.
- Result files: `{jobId:D6}_{jobName}.requests.csv` and `.series.csv` in CompletedPath (UTF-8, no BOM, CRLF line ends on Windows), each written via a `.tmp` file
  and renamed; original job file moves to ArchivePath as `{jobId:D6}_<name>`.
- Single instance: SQL application lock `MimVnaRetrieval.Engine`, Exclusive, session-owned, timeout 0. A second instance logs one error and idles, retrying each cycle.

### Suspected issues seen while documenting (NOT fixed, out of scope)
- Every CLI command (even `protect-token`, `locations`) first resolves `IOptions<ServiceOptions>`, so a bad `Service` section blocks them with exit 2.
  `Cli.RunAsync` with an empty `args` would throw IndexOutOfRange (the caller checks `args.Length > 0`).
- `protect-token` checks the 20-character minimum on the untrimmed input, but `TokenStore.Save` trims; a token padded with spaces could pass the check and be saved short.
- `TokenStore.Save` uses `File.WriteAllBytes` (not atomic): a reader during rotation can see a partial file and get a CryptographicException (not cached, so it retries on the next call).
- `TokenProvider.Get` re-reads whenever the last-write time differs, including when the file is deleted: a removed token file makes calls throw even though a cached token exists.
- `DefaultSource/DefaultStagingAe/DefaultStagingList` are not checked against their allow-lists at startup; a mismatch rejects every job that omits the directive.
- `MaxMergedWindowDays` is not cross-checked with `MaxWindowDays` (a single window can span 2 x MaxWindowDays = 180 days by default and is never rejected, merely not merged). Probably intended, but easy to misread.
- Code defaults for `BaseUrl` and `DefaultStagingAe` are site-specific values baked into code; a missing appsettings key silently points at that host/AE.
- Certificate pin: when the thumbprint matches, every TLS error (including host-name mismatch and expiry) is accepted. That is how pinning works; worth stating in the staff guide.
- `ResultWriter` passes `status`, `reason`, `copy_status` and `mim_copy_job_id` through without `Csv()`. Today they are fixed codes or IDs, so it is harmless, but a future free-text reason would bypass the formula guard.
- `Cli.RunAsync` creates a `CancellationTokenSource` that nothing cancels (Ctrl+C ends the process abruptly).

## review-group-2
- Reviewed as 02+04 (G2a) and 05+06 (G2b); no BLOCKING. Fixed: G2a-1 atomic swap with restore (+2 tests),
  G2a-5..8 and G2b-1..5 comment accuracy (Repository guard summary, NotSent incl. 429, 408 condition, arbitrary
  winner in GetQueuedCopyUids, Cli exit codes for invalid Service settings, JobFile Job/Warnings, Options stall text,
  WindowPlanner.Plan summary).
- Deferred (file in 2.9): G2a-2 raw-HTML <a href> not link-checked; G2a-3 srcset/object data not in the offline scan;
  G2a-4 git resolved via PATH incl. current directory.
- Out of scope (src behaviour; report to owner): `--modalities=,` validates with zero modalities (every request
  silently NO_MATCH); Cli with invalid Service settings exits via unhandled exception; see task-04/05/06 lists.

## task-08

Files: tools/DocsBuilder/{ApiReference.cs,ApiRenderer.cs (new),Cli.cs,BuildOptions.cs,BuildResult.cs,SiteBuilder.cs,DocsBuilder.csproj,README.md}, tests/DocsBuilder.Tests/{ApiReferenceTests.cs,Fixtures/api-fixture.xml (new),DocsBuilder.Tests.csproj,OutputTests.cs (3 CLI tests now pass `--xml`)}. DocsBuilder tests: 64 -> 93.

CLI: `--xml <path>`, default `AppContext.BaseDirectory/MimVnaRetrieval.xml`. `Cli.Run` always passes a path, so the default file must exist or the build fails with exit 1 (`<path>: XML doc file not found: <full path> (build the service ... or pass --xml)` on stderr). Library: `BuildOptions.XmlDocPath` (null = no api pages, no sidebar entry, no `api/` reservation; existing library tests rely on that), `BuildResult.ApiPages`. Cli prints `staff: N page(s) + M api page(s)`.

XML copy mechanism: a plain `<ProjectReference Include="..\..\src\MimVnaRetrieval\MimVnaRetrieval.csproj" />` in DocsBuilder.csproj (ReferenceOutputAssembly left true). The Worker SDK exe reference caused no problems; the xml is copied as a related file of the dll. Verified at `tools/DocsBuilder/bin/Debug/net10.0-windows/win-x64/MimVnaRetrieval.xml` and, transitively, `tests/DocsBuilder.Tests/bin/.../MimVnaRetrieval.xml` (the integration test uses the CLI default path against it). Side effect: DocsBuilder's output folder now also holds the service's dlls (Dapper, SqlClient, Hosting...); DocsBuilder itself does not use them. `dotnet run --project tools/DocsBuilder` builds the service first.

Design: the staff api pages are rendered once before the sites are built (SiteBuilder.LoadApi -> ApiRenderer.RenderAll) and written into the staff TEMP folder by the staff SiteJob, so the temp-then-swap is unchanged (Swap and SwapTests untouched). Missing/malformed xml, two types with one file name, duplicate ids and broken api-internal links are all BuildErrors (File = the xml path or `api/X.html`).

File naming: `api/<TypeName without namespace>.html`, dots kept for nested types, backtick arity -> dash: `TransferOutcome.html`, `Repository.html`, `SelectionEngine.html`, `WindowPlanner.PlannedRetrieval.html`, `Box-1.html` for ``Box`1``. The real xml gives 58 type pages plus `api/index.html` (59 api pages) with no collisions. Display names are `Box<T>`; type params `T`/`T1`.., method params `TMethod`/`TMethod1`..

How staff pages should link the API (task-09/12 guides and any staff-only page): from a Markdown page write `[SelectionEngine](../api/SelectionEngine.html)` (from docs/guide) or `api/SelectionEngine.html`; the checker ignores leading `./` and `../` and requires the remainder to be exactly `api/<File>.html`. Member anchors: `#M_Select_RequestRecord_JobRecord_IReadOnlyList_SeriesRecord` style (`C_`/`P_`/`M_`/`F_`/`E_` + signature with short type names, non-alphanumerics -> `_`); copy them from the generated page when needed. The link is only valid on a page whose manifest `sites` is `["staff"]` only: a page also in the user site fails with `link to docs/api/X.html is not in the user site`. The existing README link `docs/api/` (directory) is not an api page link. Manifest outputs under `api/` on the staff site are rejected as reserved when the api is built.

Rendering notes: the sidebar entry is section "Reference", order 100000 (so it sorts after any manifest section; if a manifest uses the section name "Reference" they merge and the API entry is last). Pages carry the normal TOC (h2 sections, h3 members). `<see cref>` to a member that is not in the xml renders as code text, not a type link. `--` in XML text stays `--` (the api pages do not go through Markdig/SmartyPants). Unknown XML elements (for example a literal `<img>`) are reduced to their text, never emitted as tags. Summary text is not truncated on the index: the first paragraph is shown whole, so long summaries make long rows.


## task-07

XML docs are now enforced. `MimVnaRetrieval.csproj` adds `<WarningsAsErrors>$(WarningsAsErrors);CS1591;CS1573;CS1574</WarningsAsErrors>` next to
`GenerateDocumentationFile`; that is the only src change. The compiler only reports CS1591 for publicly visible members, so
`tests/MimVnaRetrieval.Tests/XmlDocs/XmlDocCoverageTests.cs` adds `Whole_assembly_has_no_undocumented_members` (runs
`XmlDocCoverage.FindUndocumented` over `typeof(ServiceSetup).Assembly` with `MimVnaRetrieval.xml` from the output folder; lists every offender)
and `Csproj_generates_docs_and_treats_missing_or_broken_docs_as_errors` (reads the csproj as XML via `FindRepoRoot`).
`XmlDocSliceTests` was left in place (passes trivially when `XMLDOC_SLICE` is unset).

Final state: `dotnet build MimVnaRetrieval.sln --no-incremental` exits 0, 0 errors, no CS1591/CS1573/CS1574 diagnostics (the 2 remaining warnings
are CS8714 in `SampleTypes.cs` and xUnit2029 in `DocsBuilder.Tests`, both pre-existing). `dotnet test MimVnaRetrieval.sln`: DocsBuilder.Tests 93
passed, MimVnaRetrieval.Tests 138 passed (136 + 2 new).

RED evidence (temporary edits, reverted with `git checkout`; `git diff -- src` afterwards is only the csproj line):

1. Public member: deleted the two `///` summary lines on `ServiceOptions.InboxPath` in `Options.cs`. `dotnet build MimVnaRetrieval.sln` exit 1, Build FAILED:

       src\MimVnaRetrieval\Options.cs(10,19): error CS1591: Missing XML comment for publicly visible type or member 'ServiceOptions.InboxPath'

2. Internal member: deleted the whole `///` block on `internal async Task PollSubmittedAsync` in `Orchestrator.cs`. Build exit 0 ("Build succeeded", 0 errors,
   no CS1591), but the test fails:

       Failed XmlDocCoverageTests.Whole_assembly_has_no_undocumented_members
       1 undocumented member(s) in MimVnaRetrieval:
       M:MimVnaRetrieval.Orchestrator.PollSubmittedAsync(System.Threading.CancellationToken) - no XML doc entry
## task-10

Files: docs/guide/{operator-guide,process,architecture,known-limitations,security,development}.md (staff pages, all new).

Verification done:
- `dotnet build MimVnaRetrieval.sln` exit 0.
- Scratch site (manifest outside the repo: 12 guide pages, 4 records + 5 triage notes, the vendor spec copy, examples and template) built with `dotnet run --project tools/DocsBuilder -- --root . --manifest <scratch> --out <scratch>`: every link and anchor in my six pages resolves, EXCEPT the two links to `api/index.html` (operator-guide.md "Where things are" table, architecture.md intro). The branch has no API reference yet (task-08), so the checker reports `link to docs/guide/api/index.html is not in the staff site`. With those two links temporarily pointed at another page the build passed (27 pages), then the links were restored. Task-12 must check that the final generator accepts `api/index.html` from a page source in `docs/guide/` (the checker resolves links relative to the source folder; task-08's "api/*.html count as valid targets" must cover this spelling) or change the spelling.
- The five Mermaid diagrams (process x3, architecture, security) were rendered by headless Edge from the scratch site: 5 SVGs, no "Syntax error".
- A throwaway script confirmed: all 35 settable properties of ServiceOptions (29) and MimApiOptions (6) are first-cell `Section:Key` rows in operator-guide.md; the seven TransferStatus values are first-cell rows in process.md; the 13 audit events (below) are first-cell rows in security.md; all eight CLI commands are backtick tokens in operator-guide.md; no UID-shaped string, no `MRN <value>` pattern, no DOB/birth wording in the six pages.

Audit events (13) and where each comes from:
- Literal passed to `AuditAsync` in IntakeWorker.cs: `JOB_ACCEPTED`, `JOB_WARNING`.
- Literal in Orchestrator.cs: `MIM_JOB_ID_CONFLICT` (MarkSubmittedOrFlagConflictAsync), `JOB_CANCELLED` (ApplyCancellationsAsync), `TRANSFER_FAILED` (three places: PollOneAsync when MIM jobs failed, ReconcileOneAsync unattributed past the stall limit, ReconcileOneAsync attempts used up), `TRANSFER_STALLED` (PollOneAsync), `RECONCILED`, `RESUBMIT` (ReconcileOneAsync), `TRANSFER_REJECTED`, `SUBMIT_UNCERTAIN` (SubmitPendingAsync).
- `'CANCEL_REQUESTED'` inside the SQL of `Repository.RequestCancelAsync` (the only `INSERT INTO mvr.AuditEvent` other than `AuditAsync`).
- `"JOB_" + status` in `Orchestrator.CloseJobsAsync`: status is only `COMPLETED` or `COMPLETED_WITH_ISSUES`, so `JOB_COMPLETED` and `JOB_COMPLETED_WITH_ISSUES`. `JOB_CANCELLED` is NOT produced by that path (the close loop only reads VALIDATED/RUNNING jobs, and a cancelled job is already CANCELLED); it exists only as the literal above. Task-11's expected list therefore equals these 13 with no duplicates. Files rejected at intake (no job row) write no audit event.

README-vs-code discrepancies (code wins in the staff pages):
- README section 5 step 7 shares `Inbox` (Change) and `Completed`/`Rejected` (Read) separately. The task asked for one DataRoot share with submitters opening `\\<server>\<share>\Docs`. The guide documents the DataRoot share as the main path and mentions per-folder shares as an alternative (then the user pages' `\\<server>\<share>\Docs` placeholder would not match).
- README section 6/2 say 408 is "outcome unknown". Code: 408 is Uncertain only when MIM sent no error code (and 429 NotSent likewise only without a code); a 408 or 429 carrying a MIM error code falls through to the generic mapping (Rejected unless NO_SERIES, FORWARD_TIME_OUT or 5xx).
- README 7.4 says the search runs "from just before SubmittedAt". Code: `updated-since` is 2 minutes before the OLDEST SubmittedAt among all UNKNOWN transfers; per transfer a candidate must have received time >= SubmittedAt minus 5 minutes.
- README (settings table) describes `MimApi:LocationCacheMinutes` as "how long MIM location names are cached". Code: the only two callers of `LocationResolver.GetAllAsync` pass `refresh: true` (intake via ResolveAsync, and `locations`), so the cache is never used. Documented as having no effect.
- README says the merged window is "up to 120 days". Code measures end minus start <= `MaxMergedWindowDays` (so up to 121 calendar days inclusive); a single window with `--window-days` above 60 already exceeds it and is retrieved alone.
- README section 8 says event-log messages hold no MRNs. True, but they also hold file names, job names, and (for MIM API errors while polling/reconciling) up to 500 characters of MIM's reply body (`MimApiException`). security.md states this.
- README says result CSVs "leave out MRNs"; series.csv does hold Study/Series UIDs, dates and descriptions. security.md says so (research data, not anonymous).
- README says a stalled or lost-history transfer is failed; code: "MIM job history not found." fails only once past the stall limit (documented).
- README section 5 lists the install steps in a different order from the script's `.NOTES`; the operator guide follows the script (install, SQL, appsettings, protect-token, start, share).
- The data folders are secured with `/inheritance:r /grant:r` and no `/reset`: an explicit ACE added by hand to Inbox/Processing/Completed/Rejected/Archive/Secrets survives a re-run, unlike the docs folders (reset first, review fix G1-2). Stated in security.md; not a code defect.

Uncertain or dependent on other tasks:
- development.md says the build fails on a missing XML comment (CS1591/CS1573/CS1574 as errors) and that the staff site has `api/` generated from `MimVnaRetrieval.xml`. Both are true only once task-07 (WarningsAsErrors) and task-08/12 (API reference) are merged; at this branch's HEAD the csproj has only `GenerateDocumentationFile` and DocsBuilder has no API step. The DocsBuilder `--xml` option is not in this branch, so it is not documented; only `--out`, `--root`, `--manifest` are.
- development.md and known-limitations.md anchors used by others: `#not-yet-verified-test-before-production-use`, `#known-behaviour`, `#verify-*` (five explicit ids), security.md `#audit-events`, `#folder-and-docs-acls`, `#tls-and-certificate-pinning`, `#accepted-risks-and-decisions`, process.md `#reconciliation`, `#transfer`, architecture.md `#single-instance-lock`, `#how-replies-are-classified`. The pilot run sheet (task-12) should link `known-limitations.md#verify-or-group` and `#verify-reconciliation`.
- Claims from reading the code, not exercised: a job with no retrievals can close VALIDATED -> COMPLETED; an UNKNOWN transfer requeued under a cancelled job stays PENDING forever (GetDuePendingTransfers requires an active, not cancel-requested job); the clinical-list MOVE check compares the text as written. They are phrased as behaviour in known-limitations.md.
- The DataRoot share: whether submitters can list DataRoot depends on the ACL DataRoot inherits from the volume root, which the script does not set. The guide says they may see the names `Processing`, `Archive`, `Secrets` but cannot open them. I did not recommend access-based enumeration, because the Inbox grant is write-only and might then be hidden.
- "MIM tokens expire (minimum one day)" is taken from the code review (H2), not checked against MIM.
- BaseUrl is written as `https://<mim-host>:17443/...` with a note that the shipped file names the production host; the default `DefaultStagingAe` is described, not reproduced (findings task-06 asked for placeholders).

## review-group-3 (task-07, task-08)
- No BLOCKING. Fixed: G3-1 (test that no NoWarn/WarningsNotAsErrors/Directory.Build.*/.editorconfig/globalconfig/
  #pragma suppresses CS1591/CS1573/CS1574), G3-2 (constructor cref label outside the reference), G3-4 (xUnit2029).
- Deferred (file in 2.9): G3-5 cosmetic signatures (generic explicit interface impls show raw braces, operators as
  op_ names, function pointers). G3-3/G3-6 need no action.

## review-group-3b (task-10 staff content)
- G3c-1 (BLOCKING) fixed: command exit-code/settings claims corrected (Service settings load outside the try: unhandled exception, even for help; MimApi checked only when used, exit 2) in operator-guide, architecture, known-limitations.
- G3c-2..7 fixed: CREATE LOGIN note; NO_STUDY_DATE not copied; result CSV PHI list adds reference dates/windows; --xml documented; cancel results written in pass 8 of the same tick; state diagrams gain VALIDATED->COMPLETED and unattributed->FAILED.
- G3c-8, G3c-9 fixed (security table/diagram wording). G3c-10: development.md describes task-11/12 artifacts; resolved when those land.

## user-decision: Excel padding fixed in code
- User asked (2026-12-04) to fix the Excel trailing-comma trap in code rather than in the guides. This supersedes the "no src changes" scope for this one item.
- JobFileParser now reads the format line, directives, comments and header through UnpadSpreadsheetLine (drops trailing commas/spaces/tabs, unwraps a line saved as one quoted cell) and drops empty fields past the header width in data rows; extra non-empty fields are still an error. Tests: SpreadsheetSavedJobFileTests.
- Guides updated: the strip-commas step and the known-limitations row are removed; FAQ hints about stray commas removed.
## task-11

Files: `tests/MimVnaRetrieval.Tests/{DocsCoverageTests.cs, Docs/DocText.cs, Docs/DocTextTests.cs, Docs/PhiScan.cs, Docs/PhiScanTests.cs, DocsCorpus/**}`, one added `<None Include="DocsCorpus\**" CopyToOutputDirectory="PreserveNewest" />` in the test csproj, and a one-line fix in `README.md`.
`dotnet build MimVnaRetrieval.sln`: 0 warnings, 0 errors. `dotnet test MimVnaRetrieval.sln`: MimVnaRetrieval.Tests 168 passed (was 136 + 64 earlier, now includes 10 coverage tests, 8 DocText tests, 11 PhiScan tests), DocsBuilder.Tests 93 passed.

Design:
- Repo root: `XmlDocCoverage.FindRepoRoot()` (walks up from `AppContext.BaseDirectory` to `MimVnaRetrieval.sln`). Docs, examples and `src/*.cs` are read from the repo at test time, so a doc edit needs no rebuild; the corpus is read from the output folder.
- `DocText.HasToken(md, v)`: regex `(?<!`)` + backtick + `Regex.Escape(v)` + backtick + `(?!`)`. `DocText.HasTableCell(md, v)`: first cell of a row, trimmed, equals the backtick-wrapped value; rows must be in a table block (consecutive `|` lines whose second line is a separator row; `-+` with optional colons, so `:-:` works), and fenced code is skipped. `MissingTokens` / `MissingCells` return what is absent.
- Scans are done on source with `//` and `/* */` comments stripped (`DocsCoverageTests.StripComments`, string-literal aware), so doc comments cannot create or hide a literal. Test 3 scans every upper-case string literal in `SelectionEngine.cs` (`"[A-Z][A-Z0-9_]+"`). Test 4 = `AuditAsync(x, y, "LITERAL")` (third argument, literal must be followed by `,` or `)` so `"JOB_" + status` is not taken as `JOB_`) plus `'X'` values in the `VALUES (...)` list of every `INSERT INTO mvr.AuditEvent` in `src/` plus `JOB_` + every `JobStatus` except VALIDATED and RUNNING (also asserts the `"JOB_" + status` text exists in Orchestrator.cs). Expected audit list = the 13 from task-10 (verified: no duplicates, nothing extra). Expected reason list = 10 codes.
- Test 1 also asserts `Options.cs` declares exactly `ServiceOptions` and `MimApiOptions` (a new options class fails) and that at least 35 keys were found; it uses public, instance, declared-only properties with a public setter (so `DataFolders` and `MissingDataFolders()` are out).
- Test 4 hard-coded list and Test 3 list fail with "found in the source but not in the expected list: X. Add it to the docs and to the expected list." and, the other way round, "in the expected list but not found in the source".
- Test 8: fragment table in the test (`Fragment(FromSource, params Parts)`); a fragment's parts are the backtick texts of one faq.md cell, matched in order inside a message after `Line n: ` is stripped. Rules: every produced message (errors and warnings) matches a corpus fragment; every corpus fragment is matched by some message; every part of every fragment is a backtick TOKEN in faq.md (stricter than substring); the two IntakeWorker-only fragments (internal error, identical file) are `FromSource` and checked as literals in comment-stripped `IntakeWorker.cs` (and `The file is larger than` is checked there too, it is also produced by `Decode`).
- Corpus: `DocsCorpus/decode/{utf16,invalid-utf8}.txt` (binary), oversize is built in memory (a 10 MB file does not belong in git), `DocsCorpus/parse/*.txt` (14 files), and three `LocationResolver.Resolve` calls built in code (no match RPL, two RPL with one name, no match DCM). Files are `.txt` and not `.mimjob` because `.gitignore` ignores `*.mimjob` except `examples/*.mimjob` (PHI rule); they would otherwise silently not be committed. A corpus file can contain `{repeat:c:n}` (expanded by the test) so long values need no long lines. `name.profile-move.txt` / `name.profile-empty.txt` pick an options profile (MOVE allowed; all allow-lists empty); other files use allow-lists `OSU_RAD`, default staging AE, `Clinical`, `Research`/`Research Data`/`Temp Patient List`, and `MaxRowsPerJob = 5`.
- Test 10: fixed allow-lists as above; the substitution table has the ten placeholders from task-09 and `<reject-or-skip>` is substituted with `reject` (with `skip` a bad template row would be dropped silently and the test would pass, found while checking RED). The test also fails on any skipped row, and on a placeholder in the template that is not in the table (placeholders inside `# ...` comment lines are ignored: the template's own comment says "Replace every <placeholder>").
- Test 9 runs `PhiScan.ScanFiles` over every `.md`, `.mimjob` and `.csv` under `docs/` (excluding any `vendor` folder) and `examples/`, plus `README.md`. It does not scan `docs/api/assistant.html`: the spec lists markdown, `.mimjob`, `.csv` and fenced blocks; the vendor API page is generated HTML with CSS class names that look like UIDs (7 hits when HTML was included in a first run). Generated HTML is task-12's job.

Doc gaps found and fixed:
- `README.md` line 35 (the pilot example in the old README) had a numeric value in the mrn column, not SYNTH. Changed to `SYNTH0001`. task-12 rewrites the README as a hub; if that rewrite keeps a CSV example it must use SYNTH values or the sources test fails.
- Nothing else: the six guide pages, the four examples and the template from tasks 09 and 10 passed all ten tests on the first full run (after fixing the separator-row regex in my own helper: `|:-:|` columns were not recognised at first and made Tests 2, 3, 6 fail for results.md and submitter-guide.md; that was a helper bug, not a doc gap).

RED evidence (each: temporary edit, test run with `--no-build` or after rebuild for src edits, then `git checkout` of the file; the tree was clean afterwards):
- Test 1: deleted the `Service:InboxPath` row from operator-guide.md -> "settings (Section:Key table cells) missing ... Service:InboxPath".
- Test 2: deleted the `VALIDATED` row (results.md) -> JobStatus values missing VALIDATED; deleted `NO_MATCH` row -> RequestStatus missing NO_MATCH; deleted the `UNKNOWN` row (process.md) -> TransferStatus missing UNKNOWN.
- Test 3: deleted `HELD_PATIENT_ID_MISMATCH` row -> reason codes missing; renamed a literal in SelectionEngine.cs (`NO_STUDY_DATE` -> `NO_STUDY_DATE_X`, rebuilt) -> "found in the source but not in the expected list: NO_STUDY_DATE_X. Add it to the docs and to the expected list. ... in the expected list but not found in the source: NO_STUDY_DATE".
- Test 4: deleted the `RESUBMIT` row (security.md) -> missing RESUBMIT; renamed the `"RESUBMIT"` literal in Orchestrator.cs -> expected-list failure naming RESUBMIT_AGAIN; renamed `'CANCEL_REQUESTED'` in the Repository.cs SQL -> failure naming CANCEL_ASKED and the missing CANCEL_REQUESTED (so the SQL scan works).
- Test 5: un-backticked `protect-token` -> "CLI commands ... missing: protect-token"; un-backticked `help`, `--help` and `-h` everywhere -> "help / --help / -h (any one)".
- Test 6: deleted the `--max-concurrent` row -> missing `--max-concurrent`.
- Test 7: deleted the `mim_copy_job_id` row -> missing; changed the literal `"request_id,line,` to `"id,line,` in ResultWriter.cs -> "The requests.csv header literal (request_id,line,...) was not found in ResultWriter.cs."
- Test 8: deleted the `--on-row-error must be` faq row -> fragment missing from faq.md; deleted the `unterminated quoted field` row -> same; removed `skip-warnings.txt` from the test output folder -> "Fragments the corpus does not produce: Skipped / contains '#'... / exceeds the server limit; ... will be used."; reworded `--owner is longer than 128 characters.` in JobFile.cs -> "Messages with no fragment in the test table ... parse/value-errors.txt: --owner is too long."; reworded the IntakeWorker internal-error literal -> "Literals not found in IntakeWorker.cs".
- Test 9: a made-up 7-digit value in the mrn column of an example -> `examples/closest-mr-study.mimjob:17: mrn column value is not SYNTH or a placeholder` (value masked); appended to faq.md in turn: a UID under a real vendor root -> UID violation; an MRN label followed by a made-up 8-digit number -> MRN violation; a birth-date label followed by a made-up date -> birth-date violation; a fenced `csv` block with a made-up 8-digit mrn -> mrn column violation. All reported with file and line and the value masked to two characters.
- Test 10: `--selection=NEAREST` in closest-mr-study.mimjob -> "closest-mr-study.mimjob: --selection must be one of ..."; added `<new-thing>` to the template -> "template placeholders: found in the source but not in the expected list: <new-thing>"; `Jan 15` as a template reference_date -> "job-template.csv: Line 20: reference_date 'Jan 15' must be yyyy-MM-dd." (this one passed while the table said `skip`, which is why it now says `reject`).

PhiScan API for task-12 (`tests/MimVnaRetrieval.Tests/Docs/PhiScan.cs`, `internal static class PhiScan`, namespace `MimVnaRetrieval.Tests.Docs`, BCL only, compile-link it as is):
- `List<string> Scan(IEnumerable<KeyValuePair<string,string>> files)`: name -> text. Only names ending `.md .mimjob .csv .html .htm` are read (extension decides how). Returns one line per violation, `name:line: rule (masked value)`, empty when clean.
- `List<string> ScanFiles(IEnumerable<string> paths, string? displayRoot = null)`: reads from disk, ignores other extensions, shows names relative to `displayRoot` with `/`.
- `string StripHtml(string html)`: drops `<script>`/`<style>`, turns tags into spaces (`<br>` and closing block tags into newlines), HTML-decodes. Used for `.html`/`.htm` before the all-text rules. For HTML the mrn-column rule runs on every `<pre>` block (any language class).
- `bool IsScanned(string name)`, `string[] ScannedExtensions`.
- Rules: mrn column (header = any line, comment lines skipped, with a cell named `mrn`, quotes handled; values must start `SYNTH` or be `<placeholder>`; empty values are flagged too) in `.mimjob`/`.csv`, markdown fences `csv`/`text`/`txt`/`mimjob`/unlabelled, and HTML `<pre>`; UID shape `\b\d+(\.\d+){5,}\b` outside `1.2.3.4.5.` and `1.2.840.10008.`; `MRN[:\s]+(?=[A-Za-z0-9]*\d)[A-Za-z0-9]{5,}` (letter case of `MRN` as written in the spec: upper case only) unless the value starts with SYNTH; DOB / date of birth / birth date label followed on the same line (within 30 characters) by a date (ISO, d/m/y, 8 digits, `12 Mar 1980`, `March 12, 1980`).
- The caller is responsible for excluding staff `vendor/` and for choosing which generated files to pass (task-12: user and staff pages, downloads). HTML text line numbers refer to the stripped text, not the source line.
- Heads-up: the HTML rule list is only unit-tested on synthetic pages here. Generated pages with Mermaid diagrams or the API reference may contain dotted number runs (e.g. version-like or UID-like numbers inside inline SVG/JSON); if a real hit shows up, fix the page, do not weaken the rule.

Limits worth knowing:
- Test 2 cannot tell the job-status table from the request-status table in results.md: `COMPLETED` and `CANCELLED` exist in both, so deleting one of those two rows is not detected (the spec defines "appears" as a first-cell anywhere in the page). The other statuses are unique and are detected.
- Fragment boundaries (`...`) are as written in task-09's faq.md; the test enforces them as backtick tokens.

## user-decision: hold the master merge for review
- 2026-12-04: the Excel fix put job-file parser code (rows, MRNs, study filters) into this run, beyond the docs-only scope the auto-merge approval covered. The user agreed the run stops before merging to master. The branch is finished and verified, then handed over for review and a test with a real Excel-saved file. Step 2.10's auto-merge is not used.

## review-group-4 (task-11, Excel parser fix)
- G4-1 (BLOCKING, patient matching) fixed in 2e8fea8: trailing empty fields are dropped only up to the padded header width, so `BRAIN, HEAD,` under a 5-column typed header is still rejected; regression tests added.
- G4-2 fixed: a quoted line whose first cell starts with '#' is joined back (spaces next to the commas are lost; documented in known-limitations). Lines after the header are taken as written, so a quoted "#..." cell there is a data row error (G4-13b).
- G4-13a documented: a directive value ending in a comma loses it unless quoted.
- G4-3, G4-4, G4-5 fixed in 47ae2ba.
- Deferred: G4-6 (fragment parts in the same faq row), G4-7 (non-empty status sets), G4-8 (Test 7 on CodeOf), G4-9 (scan tools/DocsBuilder/README.md and DocsCorpus; parse inline job examples), G4-10 (warnings in Test 10, wider placeholder regex), G4-11 (mrn header only from the first line), G4-12 (HTML attributes/comments/scripts unscanned; task-12 relevant).
## task-12

Files: docs/guide/site.json (new), docs/api/README.md (new), README.md (rewritten as a 78-line hub), docs/pilot/2026-12-04-pilot-run-sheet.md, docs/guide/submitter-guide.md (one bullet), tests/DocsBuilder.Tests/{SiteBuildTests.cs (new, 25 tests), DocsBuilder.Tests.csproj}. No change in src/ or tools/. Totals: DocsBuilder.Tests 93 -> 121, MimVnaRetrieval.Tests 182, both green; `dotnet build MimVnaRetrieval.sln` 0 errors and 1 warning (CS8714 in tests/MimVnaRetrieval.Tests/XmlDocs/SampleTypes.cs, pre-existing). `dotnet run --project tools/DocsBuilder -- --out <temp>` exits 0: user 6 pages, staff 23 pages + 60 api pages.

Manifest (docs/guide/site.json): 23 pages (6 user guides in both sites, 6 staff guides, README -> readme.html "Documentation hub", 9 records, the vendor wrapper page) and 6 copies (4 examples + job-template.csv into both sites' downloads/, assistant.html into staff vendor/). Sidebar sections by order: Hub 5, Submitters 10-60, Staff guides 110-160, Records 210-240, Reference 300 (the generated "API reference" entry sorts after it at 100000, in the same section). Records: docs/review/*.md -> records/review/<name>.html, docs/triage/README.md -> records/triage/index.html, the five R-notes -> records/triage/<name>.html, the run sheet -> records/pilot/<name>.html. Every `../review`, `../triage`, `../pilot`, `../api/assistant.html`, `api/index.html`, `../templates/...` and `../../examples/...` link in the guides resolved with no change to the guides; the builder accepts `api/index.html` written from docs/guide/ (task-10's open question).

Decisions and gotchas:
- Vendor spec "sidebar entry and title": copies have no sidebar entry and assistant.html is copied byte-for-byte (its own <title> is "MIM Assistant API version 7.4"), so a criterion about a sidebar entry needs a rendered page. I added docs/api/README.md (rendered to staff `vendor/index.html`, title, sidebar label and h1 all "MIM Assistant API (vendor specification)", section Reference) that links the copy `vendor/assistant.html` and says it is MIM's API, not this service's. The guides still link `../api/assistant.html` directly. The page also names `assistant.yaml` in backticks only (staying in the repo).
- The API reference has no Markdown source, so the README links the other 23 pages (incl. itself, see below) and describes the API reference in prose.
- README links itself ("the Documentation hub page") so that "links every staff manifest page" is true literally. A self link in README.md resolves to readme.html.
- README headings avoid every guide heading (test compares case-insensitively with markup and `{#id}` stripped, fenced blocks skipped). The README has no fenced block and no MRN.
- Run sheet: H1 changed to "Pilot run sheet: open checks before production use (2026-12-04)" (the old title contained "README §7"); all six §7.x references now link `../guide/known-limitations.md#verify-or-group`, `#verify-reconciliation`, `#verify-event-rules`, `#verify-retention`, `#verify-multi-job-ids`, plus the section anchor `#not-yet-verified-test-before-production-use`. The review records in docs/review and docs/triage still say "README §7.x"; they are dated records and the criterion covers only the run sheet.
- Test build: SiteBuildTests builds once per run (IClassFixture) through `Cli.Run` with `--root` the real repo and `--xml` the service xml copied next to the test dll (the test project now references the service project). "Types XmlDocCoverage counts" are found by calling the private `XmlDocCoverage.TypeIsChecked` by reflection over `Assembly.Load("MimVnaRetrieval")`, so the test follows the rule if it changes; if it is renamed the test fails with a message saying so. API file name rule is re-derived (nested names joined with '.', backtick -> '-').
- The "diagram only" test looks for a `<script ...mermaid` tag or `mermaid.initialize`, not the word: development.md and the vendor wrapper mention Mermaid in prose.
- PHI scan covers 98 files (staff and user pages incl. staff api/ and records/, plus downloads); staff vendor/ excluded. No generated page needed a fix: the Mermaid and API pages produced no dotted number runs.
- Mutation checks (temporary edits, reverted): `<site host name>` in faq.md fails the user-site test; a made-up dotted id in architecture.md fails the PHI-scan test (staff/architecture.html:1586); a fenced block in README fails the README test. RED before GREEN: with no manifest 22 of 25 new tests failed.
- bash tool in this environment collapses doubled backslashes in heredocs and python `\b` becomes a backspace; C# with backslashes was written with the Write/Edit tools. The guides, README and run sheet use CRLF line endings; edits kept them.

README facts moved: the old README was already fully covered by the guides (task-09/10 moved it). I compared fact by fact (job-file rules, directives, columns, statuses, reason codes, retries, results, cancel, install steps, script behaviour, TLS, settings, MIM behaviour table, the five unverified items, PHI list, troubleshooting, queries). One fact was missing from the user pages and moved to docs/guide/submitter-guide.md (Directives notes): a location can be written as its name or its MIM unique ID, and an ambiguous name is rejected with the ID to use (README section 1, "Location values..."). The ASCII flow diagram and the "why two steps" paragraph are in architecture.md/process.md (Mermaid diagrams and prose). The README-vs-code discrepancies in the task-10 section stand: the guides follow the code.

## review-loop-pass-1
- Code review: CR-1 (BLOCKING, study filter) fixed: padding is dropped only in a uniformly padded file (every line from the format line to the header has the same width W > header columns) and only for rows of exactly W fields. Regression tests for both reported inputs, a mixed-width file, and an over-wide row. Residual risk (an Excel file later hand-edited) recorded in known-limitations; pilot run sheet gains Test C (real Excel save, >16 rows, leading zeros).
- Spec review: no BLOCKING; all AC1-15 and 13 tasks met.

## Deferred
- CR-2: Excel may stop padding rows after ~16 lines (fails safe as a row error); verify in pilot Test C before loosening anything.
- CR-3: SiteBuilder.Swap does not restore the old first site if deleting a half-placed site fails (docs output only).
- SP-1: vendor/assistant.html (byte-for-byte copy) loads Redoc and fonts from a CDN; docs/api/README.md says it needs no server but not that it needs internet.
- SP-2: SiteBuildTests skips the whole vendor/ folder, including the rendered vendor/index.html, in the AC3/5/6/PHI tests.
- SP-3: the external-resource test does not scan assets/docs.css.
- SP-4/SP-5/SP-6: workflow files (.dev-worktrees.json, project-profile.yml), the docs/api/README.md wrapper page, and the reworded run-sheet title are unrequested but intentional.
- G1-3, G1-4, G1-5, G2a-2, G2a-3, G2a-4, G3-5, G4-6..G4-12: see their review sections above.

## review-loop-pass-1-verify
- CR-1 fix VERIFIED (both reported inputs rejected; genuine Excel files parse; unpadded files unchanged; padding tests correct). Leftover case, allowed by the rule and documented in known-limitations: an Excel-saved, uniformly padded file into which someone later types a row with an unquoted comma and an empty last column. Not a code bug; closing it would need a different rule (for example rejecting unquoted commas in description values), which is a user decision.
- Run state: CLEAN. Master merge held for user review by user decision.
