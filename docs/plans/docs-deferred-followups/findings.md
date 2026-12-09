# Findings: docs-deferred-followups

Spec: docs/specs/2026-12-05-docs-deferred-followups.md. Plan: plan.json (5 tasks; groups [01,02,03,04], [05]).
Baseline at 46809a0: build 0 errors (1 pre-existing CS8714 warning in SampleTypes.cs); DocsBuilder.Tests 141 passed, MimVnaRetrieval.Tests 203 passed.
Vault: [[fix-removes-test-failure-inducer-vacuous-green]] (run every new test red first); [[precommit-dotnet-format-crashes-with-sln-and-csproj-at-root]] (watch the commit gate).
No src/ changes. Target branch is main (profile says master).

Each task appends `## task-NN` below: files changed, decisions, gotchas, and how each new test was shown red.

## task-01

Files: tools/DocsBuilder/SiteBuilder.cs, tools/DocsBuilder/GitInfo.cs; tests SwapTests.cs, LinkTests.cs, ReviewFixTests.cs, new GitInfoTests.cs. InternalsVisibleTo DocsBuilder.Tests was already in DocsBuilder.csproj. DocsBuilder.Tests 141 -> 178 passed; build 0 errors (same 1 CS8714 warning); `dotnet run --project tools/DocsBuilder -- --out <temp>` exits 0 (no doc needed fixing).

Decisions
- CR-3: in Swap's rollback, if move(live, live+tag+"-new") fails, `Directory.Delete(live, true)` is tried in place; the existing restore loop then restores the old site because the live path is gone. If both fail, the leftover is still reported through SwapRestoreException.
- G2a-2: raw HTML is read only from Markdig HtmlInline.Tag and HtmlBlock.Lines (code spans, fenced and indented code are other node types). Raw `id`/`name` attributes (any tag) are added to Parsed.Ids, so Markdown links to another page's raw anchor also work. In `<a href>`: `#x` must exist in the page; `//host`, http, https, mailto pass; other schemes give "unsupported link scheme" (same as Markdown links); any other relative target is an error saying to use Markdown link syntax. Line = block/inline line + newlines before the tag. Attribute regexes use a `(?<![\w:\-])` lookbehind so data-href / xlink:href are not read.
- G2a-3: no code change; tests added to ReviewFixTests.
- G2a-4: `internal static GitInfo.Resolve(name, pathEnv, pathExt, isWindows)`. Rooted name: returned if the file exists. Name with / or \ that is not rooted: null (it would resolve against the current directory). PATH split on Path.PathSeparator (the real platform's); entries are trimmed and unquoted; relative/empty entries skipped. Windows: name with an extension as given, else PATHEXT in order (default .COM;.EXE;.BAT;.CMD). ShortCommit runs the resolved full path, Unknown when null.

Gotchas
- The existing test Failed_swap_that_cannot_restore_says_where_the_previous_copy_is broke after the CR-3 fix (the in-place delete now succeeds, as intended). It is kept with the same assertions plus an assertion on the exception type, and now makes the delete fail too by holding an open FileStream (FileShare.Read) on a file in the placed site. Windows-only behaviour, which matches the project (net10.0-windows).
- Resolve returns the path with the PATHEXT casing (git.EXE); GitInfo tests compare ignoring case.
- Heredoc/inline Python edits collapsed double backslashes in this environment; C# edits were made with the Edit tool.

Red-first record
- CR-3 Failed_move_aside_of_a_placed_site_is_deleted_in_place_and_the_old_site_is_restored: red on unfixed code (Assert.Throws expected IOException, got SwapRestoreException "the previous output could not be restored"); green after fix.
- CR-3 cannot_restore (both fail): was green before, red after the fix until the lock was added (see Gotchas); green with the lock.
- G2a-3 Object_embed_and_source_pointing_outside_the_site_fail_the_build (3 cases): pass on unfixed code, as the spec expects. Pinning shown by disabling a regex with a `(?!)` prefix: ExtSrc off -> the `<object data=//...>` and `<embed src=https://...>` cases fail; ExtSrcset off -> the `<source srcset="a.png 1x, https://...">` case fails. Regexes restored (grep for `(?!)` finds none).
- G2a-2 on unfixed code: red were the missing-anchor test (block), the paragraph inline test, the multi-line block line-number test, 5 relative-link cases, and the cross-page raw-id test (9 failures). Guard tests that pass on unfixed code: raw ids/heading ids build, external/mailto/bare `#` build, code span/fenced/indented code not checked. Shown non-vacuous by mutation: removing the raw-id collection fails the raw-id test and the cross-page test; making RawHtml also yield code spans and code blocks fails the code-span test. The external/mailto guards were not mutated.
- G2a-4: GitInfoTests red on unfixed code because GitInfo.Resolve did not exist (compile error CS0117). After implementing, mutated Resolve to accept relative PATH entries and to fall back to "." when PATH is unset: A_match_in_the_current_directory_is_never_returned, A_match_in_the_app_directory_is_never_returned and A_relative_path_entry_is_never_used fail; restored, all 17 pass. The two ShortCommit tests (unresolvable bare name, missing absolute path -> Unknown) already held before the change because Process.Start threw; they pin behaviour. Positive bare-"git" resolution is covered by the existing OutputTests footer test.
## task-04

Commit f1c3aac. Files: `tests/MimVnaRetrieval.Tests/DocsCoverageTests.cs`, `Docs/PhiScan.cs`, `Docs/PhiScanTests.cs`. No `src/` change, no doc or example fixed (the tightened checks found nothing). MimVnaRetrieval.Tests 203 -> 217 passed; DocsBuilder.Tests 141 passed (PhiScan.cs is linked there; still standard-library only); build 0 errors, 0 warnings.

Decisions
- Job-block extraction (`InlineJobBlocks`), the corpus scan with allow-list (`ScanCorpusTexts`), the row lookup for G4-6 (`TableRows`/`FragmentsNotInOneRow`) and the parser-cleanliness check (`ExampleFailures`) all live in DocsCoverageTests. PhiScan only got G4-11.
- G4-6 requires the parts in one table row (any cell of the row), as the spec says, not in one cell.
- G4-9 corpus: every `*.txt` under DocsCorpus (16 files, `decode/` included) is read as Latin-1 with BOM detection, so the UTF-16 and invalid-UTF-8 files are scanned too, and passed to `PhiScan.Scan` once per file under the name `<file>.mimjob` (PhiScan chooses rules by extension). Only the two allow-list entries named in the plan were needed; no other bad value exists. An allowance covers a violation in its file when the violating line contains its value.
- G4-9 inline blocks: `ExampleFailures` is the one helper behind Test 10 and the inline test, so the inline blocks are also warning-free and marker-free (stricter than "no errors"). 4 blocks found today (submitter-guide.md x1, examples.md x3). Docs under `docs/vendor` are skipped, as in Test 9.
- G4-10: placeholder check is `<[^<>\r\n]+>` plus `\b(TODO|TBD|XXX)\b` over the lines the parser reads (non-`#` lines and `#MIM` lines), after substituting the known template values. The template's own SameSet check uses the same wide token regex.
- G4-11: only the first line that is not blank and not `#...` is the header. If it has no `mrn` cell the block has no mrn column. A data row that contains a cell `mrn` is now data and is checked (it used to silently become a new header).

Gotchas
- Backslashes in a Python heredoc passed through the Bash tool were unescaped (`\r\n` became real newlines and broke C# strings). Use the Edit tool for C# containing backslashes.
- The mutations below edited tests or docs temporarily; all were reverted (`git checkout` / file copy) before the commit.

How each test was shown red
- G4-11: new PhiScanTests test failed on the old ScanMrnColumn ("Collection was not empty"), green after.
- G4-6: helper test with stub = old check (parts anywhere in the doc) failed on the split-across-two-rows case; green with the row check. Test 8 itself passes on the real faq.md.
- G4-7: with `ConstValues` mutated to return nothing, the old Test 2 PASSED (vacuous); the new Test 2 fails with "No JobStatus constants were found by the scan." Green after reverting the mutation.
- G4-8: with `Src("ResultWriter.cs")` mutated to prepend a commented-out header literal, the old Test 7 failed (matched the comment); the CodeOf version passed under the same mutation.
- G4-10: helper tests ran against stubs with the old logic (errors only; `<[a-z][a-z-]*>`): 6 failures (warning case, `<Some Value>`, `<REPLACE_ME>`, TODO, TBD, XXX); green after tightening. Real examples and template needed no fix.
- G4-9 helpers: stubs returning empty failed both helper tests (block extraction, allow-list by file and value, stale entry); green after implementing.
- G4-9 real tests (green on first run, so shown red by mutation): corpus test with an extra bogus allowance fails ("match nothing any more"); with the allow-list emptied it fails on the two known values (`row-errors.txt:10`, `skip-warnings.txt:11`); a UID-shaped line added to tools/DocsBuilder/README.md passes without the README append and fails with it; a `--bogus` directive in an examples.md block and an `--exclude-series=localizer #x` warning in the submitter-guide.md block each fail the inline test.

## task-02

Files: tools/DocsBuilder/ApiReference.cs, tests/DocsBuilder.Tests/ApiReferenceTests.cs (new class ApiSignatureCosmeticsTests). ApiRenderer.cs needed no change: headings and cref labels already read ApiMember.Signature / Name. DocsBuilder.Tests 178 -> 257 passed; build 0 errors (same CS8714 warning); `dotnet run --project tools/DocsBuilder -- --out <temp>` exits 0.

Decisions
- Member name is now computed by `MemberName` (operators, conversions, explicit generic interface impls), so Name, Signature and the cref label for an in-reference member all agree. `MemberShortLabel` (crefs to members not in the reference) uses the same helper, so it gives `Thing.operator +` / `Thing.IEquatable<Thing>.Equals`.
- Explicit implementations: only interfaces with `{` are rewritten (split at the last '#' outside braces, interface part parsed with the existing IdTypeParser after '#' -> '.'). Non-generic ones (`System#IDisposable#Dispose` -> `System.IDisposable.Dispose()`) are deliberately unchanged so their anchors do not move (criterion: only affected members change).
- Operators: full table of overloadable names including C# 11 checked forms and C# 14 compound assignment (op_AdditionAssignment ... op_UnsignedRightShiftAssignment, op_IncrementAssignment). Compound multiplication is op_MultiplicationAssignment; both op_CheckedMultiplicationAssignment and op_CheckedMultiplyAssignment are accepted. Output form `operator +(Vec, Vec)`, `operator true(Vec)`, `operator checked +(...)` is written as `operator checked +`.
- Conversions: `implicit operator Vec(int)`, `explicit operator int(Vec)`, `explicit operator checked long(Vec)`; no " -> Type" suffix since the target is in the name.
- Function pointers: new TFunc node; `=FUNC:Ret(P1,P2)` renders `delegate*<P1, P2, Ret>`. The parser is lenient: missing return type reads as void, missing/unbalanced parameter list reads as far as it goes, unreadable tail is skipped to the closing ')'. `[]` and `*` suffixes after a function pointer work through the existing postfix loop.
- Anchors: derived from Signature as before. Different operators with the same parameter types (`==`, `!=`, `<`) collapse to the same base anchor and get `_2`, `_3` by the existing sort order (Name, then ParamCount, then Signature) - deterministic, but not self-describing.

Gotchas
- The doc ID of an explicit implementation has a '.' between the declaring type and the mangled name (`M:N.C.System#IEquatable{N#Foo}#Equals`). The lead's `M:N.C#System#...` spelling parses with declaring type `N` and member `C#System#...`; it still renders `IEnumerable<T>.GetEnumerator()` (covered by a test case).
- Real service XML: the generated site is byte-identical before and after (diff -r of both builds), so no existing anchor moved.
- Working copy files are CRLF (autocrlf); the Edit tool and sed kept that.

Red-first record (all against unchanged ApiReference.cs; 69 of 74 new cases failed, 5 passed)
- Explicit generic impls: Actual `C.System.Collections.Generic.IEnumerable{T}.GetEnumerator()`, `N.IMapper{N.Foo}.Map<TMethod>(TMethod)`, `N.IHasEvent{N.Foo}.Changed`.
- Operators: Actual `op_Addition(Vec, int)`, `op_CheckedExplicit(Vec) -> long`, etc. (every operator and conversion case failed).
- Function pointers: all 7 delegate* cases failed (raw `=FUNC` text); 3 malformed cases failed (`=FUNC:`, `=FUNC:(System.Int32)`, `=FUNC:)` still contained `=FUNC`).
- Passed on unfixed code (guards): non-generic explicit impl unchanged; 4 malformed function-pointer inputs that did not throw (they printed garbage but not the marker).
- Built-page test (Built_pages_show_the_new_signatures_keep_file_names_and_unique_anchors) red before, green after; it also pins `api/Vec.html` file name, no duplicate ids, no broken links, and the ordinary-member anchor `M_Plain_int`.
- The test run after the first implementation had one failure (op_MultiplicationAssignment name) - fixed in the table, then two extra checked-compound cases and three MemberShortLabel cases were added.
## task-03

Files: tests/MimVnaRetrieval.Tests/XmlDocs/XmlDocCoverage.cs, XmlDocCoverageRuleTests.cs, SampleTypes.cs, DocIdBuilderTests.cs, plus SampleDocs.xml (the hand-written fixture needs entries for the new sample records; not in the plan's file list). No src/ changes. MimVnaRetrieval.Tests 217 -> 227 passed (10 new), DocsBuilder.Tests 178 passed, XmlDocs filter 53 passed, build 0 errors (same CS8714). `TypeIsChecked` keeps its private name and signature; no new suppressions.

Decisions
- G1-3: `TypesDeclaredIn` now does one pass over the source: comments and string/char literals (including verbatim, interpolated and raw strings) are blanked, then `{`/`}` nesting is tracked with a scope stack (namespace / type / other). File-scoped `namespace X;` and block `namespace X {}` (nested blocks joined with '.') give the namespace; the enclosing-type chain comes from the type scopes. Declarations inside method bodies or accessors are ignored. Key is (namespace, "Outer+Inner") with generic arity stripped, compared with (Type.Namespace, chain of DeclaringType names). The existing test fixture source now declares `namespace MimVnaRetrieval.Tests.XmlDocs.Samples;` (it used to say `Whatever`, which only worked because of name-only matching); expectations unchanged.
- G1-4: positional only if the type has a method `Deconstruct` carrying [CompilerGenerated] (Roslyn marks the synthesized one; a handwritten one is not marked). Primary ctor = non-generated instance ctor whose parameter names and types equal Deconstruct's out parameters in order; only its parameters exempt properties.
- G1-5: the compiler-to-DocId direction already existed (Every_entry_the_compiler_wrote_...). Added the reverse test. To make it expressible without duplicating private rules, FindUndocumented's member filter was extracted into public `CheckedTypes(Assembly)`, `CheckedMembers(Type)` and `CheckedMember` (Member, Id, ImplicitCtorCandidate, PositionalProperty, EntryOptional); FindUndocumented uses them (behaviour unchanged, all prior tests green). The test asserts every checked type/member, except those the checker does not require an entry for, has its DocId in MimVnaRetrieval.xml, and that more than 100 checked members were found.
- DocId needed no fix: it agrees with the compiler for every member of MimVnaRetrieval. Note that MimVnaRetrieval has no generic methods, so the ``N arity rule is only covered by the DocIdSample tests, not by the real-assembly round trip.
- Extra guard: TypesDeclaredIn_over_all_real_source_files_finds_every_handwritten_non_delegate_type scans every src/MimVnaRetrieval .cs file and asserts every non-generated, non-delegate, non-Program type of the assembly is found (checks the scanner on real code).

Gotchas
- Python/heredoc edits through the Bash tool collapse `\n` to a real newline in C# strings again (the first attempt of the all-real-files test did not compile); the final text uses Environment.NewLine, and the G1-5 test was written with the Edit tool.
- Samples that must stay red on the old rules: NonPositionalRecord (ctor params Named/Listed match properties; fixture has `<param Named>` and a P: entry for Listed), PositionalWithExtraCtor(string A) with a second ctor (string Extra, int count), RecordWithHandwrittenDeconstruct. Same-name types for G1-3: Samples.Other.NoTypeEntry, Samples.Other.WithNested(.Shown), Samples.OtherOuter.Shown.

How each test was shown red (all on the unchanged XmlDocCoverage.cs)
- G1-3: TypesDeclaredIn_does_not_return_a_same_named_type_of_another_namespace ("Collections differ", Samples.Other.NoTypeEntry also returned), ..._reads_nested_block_namespaces_... (same), ..._matches_the_enclosing_type_chain (Other.WithNested and OtherOuter.Shown returned too). The pre-existing TypesDeclaredIn_reads_declarations test also went red once the new same-named samples existed ("Shown" three times). The braces/strings test (TypesDeclaredIn_is_not_confused_by_braces_in_strings_and_comments_or_by_member_bodies) was red on the old code too; it was not separately mutated to prove Blank() is what keeps it green.
- G1-4: A_record_without_a_generated_Deconstruct_... (old rule reported Named as "positional record property" and exempted nothing else), A_handwritten_Deconstruct_... (expected P:...Name, got none: wrongly exempt), Only_the_constructor_matching_Deconstruct_exempts_properties (Extra reported as positional without a param tag). A_positional_record_struct_is_exempt_by_param_tag passes on both (guard).
- G1-5: first run was red as a compile error (CheckedTypes/CheckedMembers missing); after the extraction it passed on first run (DocId already right). Mutation: ParameterList joining with ", " instead of "," made it fail listing the multi-parameter members (CertificatePin.Matches, IntakeWorker ctor, ...); restored (cmp against a backup). A second mutation (generic method arity `` -> `) did not fail because the assembly has no generic methods.
- Real-source scan test: with the file-scoped namespace prefix removed from the scanner, it and four other TypesDeclaredIn tests failed; restored.

## orchestrator notes
- task-03 touched tests/MimVnaRetrieval.Tests/XmlDocs/SampleDocs.xml (not in plan files): fixture entries for the new sample records. Accepted; no overlap with other tasks.
- task-02 nit for review: operators with identical parameter lists (==, !=) get _2 anchor suffixes.

## review-group-1 (tasks 01-04)
- No BLOCKING. Build 0 errors; DocsBuilder.Tests 257, DocsCoverage/PhiScan/XmlDocs 96; real docs build exit 0.
- Fixed by orchestrator (spec wording): W1-1 GitInfo.Resolve used IsPathRooted (accepts C:rel and \rel); W1-2 raw <a href="//host"> skipped although the spec allows only http/https/mailto.
- Deferred (file in 2.9): W1-3 raw id/name anchors from any tag and inside quoted attribute text, <area href> unchecked; W1-4 operator anchors collide for any same-parameter pair (+/-, </>), suffix order-dependent; W1-5 XmlDocCoverage.Blank treats @"""abc" as a raw string; W1-6 cannot-restore SwapTest is Windows-only (comment); W1-7 GitInfoTests write probes into the shared bin dir under parallel xUnit; W1-8 partial Directory.Delete in rollback can leave part of a new site (reported); W1-9 assert the PHI docs scan finds at least one mrn column.

## task-05
- Files: SiteBuildTests.cs, PhiScan.cs, PhiScanTests.cs, docs/api/README.md, docs/triage/README.md. No change to the csproj (existing PhiScan.cs link reused), src/, GitInfo.cs or SiteBuilder.cs.
- G4-12: PhiScan.ScanText(name, text) is a public entry point on the existing text rules (it calls the same private ScanAllText, so no rule copy; no tag stripping, no extension filter, no mrn-column/table rules; PhiScan.cs still standard-library only). SiteBuildTests extracts attribute values, comments and script contents of every built .html page (both sites) plus any .js file, skipping only assets/mermaid.min.js and vendor/assistant.html by name, and scans them with ScanText. The real site is clean.
- Planted values (UID outside the roots, "MRN: " + 8 digits, "DOB: " + ISO date) are built at run time and planted into a temp copy of the built output, in an attribute, a comment and a script each; each case yields exactly 3 violations for staff/index.html. A second test shows the two skips are by name only (same text in vendor/index.html or another .js file is found).
- SP-2: HtmlFiles(includeVendor) became HtmlFiles(includeAssistant): it now drops only vendor/assistant.html. All the includeAssistant:false tests (external resource, chrome, Mermaid, sidebar, PHI) therefore visit vendor/index.html; none flagged a problem. The vendor sidebar test needed one expectation change: on vendor/index.html itself the sidebar entry is the current page (href="index.html" aria-current="page"), not ../vendor/index.html.
- SP-3: docs.css of both sites is checked for url(http:/https:/ //...) and @import; planted cases (six variants) in a temp copy fail it. The real css is clean.
- SP-1 and triage README wording changed as specified. assistant.html really does load https://cdn.redoc.ly/... and https://fonts.googleapis.com/....

How each check was shown red
- ScanText: PhiScanTests did not compile (CS0117, no ScanText) before the method existed.
- Hidden-text and CSS checks: temporary mutations (HiddenText returning nothing; the two CSS regex tests short-circuited with `false &&`) made 14 tests fail (the three planted-case theories, the extraction test, the skip test, six planted-CSS cases, plus the SP-2 tests below); mutations removed afterwards.
- SP-2: the new helper test and the PHI test's new vendor/index.html assertions failed on the old "skip all of vendor/" filter.
- Counts: DocsBuilder.Tests 272 (was 257), MimVnaRetrieval.Tests 230 (was 227).

## review-loop-pass-1
- /code-review (fresh Opus, full PR diff): no BLOCKING. Tests 275 + 230 green; site built on main and on the branch differs only in the two edited prose paragraphs. Changed assertions checked: none weakened (vendor/index.html now included and checked for aria-current).
- Spec axis (fresh Opus, plan.json criteria): every criterion of task-01..05 MET; no src/ change; nothing out of scope touched.
- Deferred, filed as `hardening` issues: #2 raw-HTML anchor rules (W1-3, SP2-1); #3 operator anchors and cref labels (W1-4, CR2-2, CR2-3); #4 XmlDocCoverage.Blank string edge cases (W1-5, CR2-4); #5 PhiScan mrn header detection (CR2-1, W1-9); #6 test hygiene (W1-6, W1-7); #7 Swap partial delete (W1-8).
- Accepted as is (recorded, no issue): SP2-2 raw `<a href>` with other schemes (tel:) is an error, same rule as Markdown links; inline job blocks must also be warning-free (matches G4-10). SP2-3 the G4-12 scan also covers built .js files (stricter).
- No BLOCKING fix made, so no verification pass needed. Run state: CLEAN.
