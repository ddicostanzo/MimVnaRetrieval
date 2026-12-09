# Findings: hardening #4-#7

Spec: `docs/specs/2026-12-07-hardening-4-7.md`. Plan: `docs/plans/hardening-4-7/plan.json` (the contract; criteria verbatim).

## Summary
- task-01: #4 XmlDocCoverage.Blank. Verbatim check before raw; `$"`/`$@"` hole tracking, nested.
- task-02: #5 PhiScan. Skip an Excel-quoted `#` directive before the header only; CountMrnColumns(+InFiles) per-file dictionary; docs-scan contributor assertions.
- task-03: #7 Swap. Never delete in place; `delete` seam; leftover `-new` reporting (IO/UA only); W1-6 lock comment; merge the old in-place-delete test.
- task-04: #6 W1-7. GitInfoTests in the "GitInfo serial" DisableParallelization collection.
- task-05: integration verify.

Guardrails: nothing under src/ changes; red first on behaviour; synthetic values only; ~/.claude/hooks/pre-commit.sh; use the Edit tool for C# (heredocs collapse backslashes); tests need LocalDB.
Baselines: DocsBuilder.Tests 275, MimVnaRetrieval.Tests 230.

Each task appends `## <task-id>` below (append only).

## task-02
Files: tests/MimVnaRetrieval.Tests/Docs/PhiScan.cs, Docs/PhiScanTests.cs, DocsCoverageTests.cs (the task's `files`; nothing under src/).
- PhiScan: new `FindMrnHeader(lines)` returns (headerLine, mrnColumn) or null. It is the single header routine used by `ScanMrnColumn` and `CountMrnColumns`. Before the header, a line is skipped if blank, starts with `#`, or its first CSV-unquoted cell starts with `#` (Excel-quoted directive). After the header the old rule stays (only unquoted leading `#` lines skipped). New `MrnBlocks(ext, raw, text)` iterator is the single block extractor for Scan and CountMrnColumns (job/csv = whole file, HTML = each `<pre>`, markdown = fenced blocks in BlockLanguages). `ScanMarkdownBlocks` was folded into it. `CountMrnColumns` and `CountMrnColumnsInFiles` added; Scan/ScanFiles/ScanText signatures unchanged; standard library only. Class summary documents the quoted-directive rule.
- Tests added: 3 (AC7/AC8/AC9+9b) plus 7 (AC10 variants, InFiles); docs scan test (AC11) now asserts job-template.csv, closest-mr-study.mimjob and a docs/**/*.md key each >= 1.
- Red (stub CountMrnColumns* returned an empty dictionary): 8 PhiScanTests failed on behaviour: An_Excel_quoted_directive_... ("Assert.Single() Failure: The collection was empty"), CountMrnColumns_never_counts_markdown_pipe_tables (ContainsKey false), CountMrnColumnsInFiles_... (Expected ["sub/a.mimjob"], Actual []), and 5 other CountMrnColumns_* (missing keys). The AC8/AC9/AC9b guards passed. Gotcha: the DocsCoverageTests AC11 edit had not applied yet when the red run happened, so its red was not recorded separately (with the stub it would have read 0 counts).
- Green: MimVnaRetrieval.Tests 240 (230 + 10), DocsBuilder.Tests 275. Docs and built-site PHI scans 0 violations.
## task-03

Files changed: `tools/DocsBuilder/SiteBuilder.cs`, `tests/DocsBuilder.Tests/SwapTests.cs` (the task's `files`, nothing else).

Decisions
- `Swap(temp, outDir, move = null, delete = null)`; `delete` defaults to `d => { if (Directory.Exists(d)) Directory.Delete(d, true); }`. A parameter, not a static. Every delete inside Swap (the `-new` discard, the parked `.old-` cleanup) goes through it. `TryDelete` stays only for `Build`'s temp cleanup.
- Rollback never deletes a live path. A placed site that cannot be moved aside is added to `notRestored` as `{live} (left as the new site; the previous copy is at {aside})` or `... there was no previous copy)`, and the parked-restore loop skips it (no double listing).
- Leftovers: a failed `-new` delete adds the path to `leftovers`. Suffix `; the discarded new site could not be deleted: <paths joined ", ">` is only used when the original failure is IOException/UnauthorizedAccessException. SwapRestoreException gets it after the not-restored list; otherwise a plain `IOException(failure.Message + suffix, failure)`; non-IO failures are rethrown (`throw;`, same instance) or give today's SwapRestoreException with no suffix.
- A `-new` leftover join with `, ` cannot be exercised with 2 paths: only one site can be placed when a failure occurs (the failure is in the placing loop), so the tests check the single-path form.
- XML doc on Swap (summary and params) and the rollback comment describe the new behaviour; the cannot-restore test comment states the lock proves no in-place delete and relies on Windows share semantics (no FileShare.Delete, net10.0-windows).

Tests: the old `Failed_move_aside_of_a_placed_site_is_deleted_in_place_and_the_old_site_is_restored` is merged into `Failed_swap_that_cannot_restore_says_where_the_previous_copy_is` (two-file new user site, locked index.html, recording delete seam). Added 7 tests (4 guards/no-regression): no-previous-copy listing; restore-scenario and success-scenario recording guards (success also asserts a throwing delete stays silent); discard-failure plain IOException; suffix after not-restored list; non-IO failure Assert.Same; non-IO failure with not-restored gives SwapRestoreException without leftovers.

Gotcha: in a "cannot restore" move seam, `to == userLive` also matches placing the new site; condition must also check `from` contains `.old-`.

Red (stub: `delete` param added, in-place delete routed through it, otherwise old behaviour): 4 failed, 6 passed.
- Failed_swap_that_cannot_restore_says_where_the_previous_copy_is: message lacked `{userLive} (left as the new site; ...`.
- Placed_site_that_cannot_be_moved_aside_is_listed_even_when_it_had_no_previous_copy: expected SwapRestoreException, got plain IOException.
- Failed_discard_delete_is_reported_in_a_plain_IOException_...: message was "simulated lock" with no suffix.
- Failed_discard_delete_is_appended_after_the_not_restored_list: message did not end with the suffix.
Guards (restore/success recording, both non-IO tests) passed before and after, as expected.

Green: DocsBuilder.Tests 281 (275 - 1 + 7), MimVnaRetrieval.Tests 230, build 0 warnings/0 errors.

## orchestrator: task-02 AC11 red check
The task-02 implementer applied the AC11 docs-scan assertion after its red run. The orchestrator stubbed `CountMrnColumnsInFiles` to return an empty dictionary in the task-02 worktree. `Test9_no_PHI_shaped_text_in_the_documentation_sources` then failed with "job-template.csv contributes no mrn column to the PHI scan." The stub was reverted with git checkout.
## task-04
- #6 W1-7. `tests/DocsBuilder.Tests/GitInfoTests.cs` only; nothing under src/ touched.
- Added `[CollectionDefinition("GitInfo serial", DisableParallelization = true)] public sealed class GitInfoSerialCollection { }` and `[Collection("GitInfo serial")]` on GitInfoTests.
- Reflection test `GitInfoTests_run_in_a_non_parallel_collection` reads the names via `CustomAttributeData` (xUnit 2.9.3 attribute objects expose no `Name`), requires exactly one definition with that name, and checks the named argument `DisableParallelization = true`.
- Red (before attributes): `Failed ... GitInfoTests_run_in_a_non_parallel_collection - GitInfoTests has no [Collection] attribute.` (1 failed, 0 passed). It compiled against the unchanged code.
- Green: DocsBuilder.Tests 276 passed (275 + 1); full sln run: MimVnaRetrieval.Tests 230 passed, DocsBuilder.Tests 276 passed. All existing GitInfoTests stay green.
- Grep (GetCurrentDirectory, SetCurrentDirectory, Environment.CurrentDirectory, BaseDirectory, AppDomain, Assembly.Location) over tests/DocsBuilder.Tests: writers into the current or app directory are only GitInfoTests (lines 76, 91, 103, 124: WriteAllBytes probe files, deleted in finally). Other hits are read-only: SiteBuildTests.cs:24 (reads MimVnaRetrieval.xml), ApiReferenceTests.cs:9,11,424,431 (read fixture/real xml), FixtureRepo.cs:46 (walks up to find the .sln). No other class writes there; nothing moved.
- Pre-existing, unrelated: CS8714 warning in MimVnaRetrieval.Tests/XmlDocs/SampleTypes.cs.
## task-01
Files changed: `tests/MimVnaRetrieval.Tests/XmlDocs/XmlDocCoverage.cs`, `tests/MimVnaRetrieval.Tests/XmlDocs/XmlDocCoverageRuleTests.cs` (the task's `files`; nothing under src/).

Decisions
- `Blank` now delegates to `SkipString` / `SkipHole` / `SkipChar`. The verbatim prefix (`@`, `$@`, `@$`) is checked before the raw-string branch. Raw strings are unchanged.
- `$"`, `$@"`, `@$"`: `{{` and `}}` are escapes outside holes; a single `{` opens a hole. Holes track `{` depth and skip nested string literals (recursively, so verbatim, interpolated and raw) and char literals. A newline is allowed inside a hole. Outside holes a non-verbatim string still ends at a newline.
- In a `$@` hole `""` is an empty string (nested literal), outside holes it is an escaped quote.
- A hole that never closes blanks to the end of the opening line (or input), never throws. Unterminated non-hole literals behave as before.

Red evidence (current Blank, 9 failures of the new tests, all on behaviour via Assert.Equal on declared type ids)
- AC1 verbatim before raw (`@`, `$@`, `@$`): NoTypeEntry not found (everything blanked to the end of input).
- AC2 `$"{(x ? "} class NoTypeEntry {" : "b")}"`: phantom NoTypeEntry reported.
- AC3 nested `$"{$"{y}" + ...}"`, and `$@`/`@$` hole variants: phantom reported.
- `$@"say ""hi"" {(x ? "" : "} class ...")}"`: phantom reported.
- Newline in hole: phantom reported.
Guards green before and after: char literal in hole, `{{ }}` text, raw and `$"""` raw strings, non-verbatim `$"` ends at newline, malformed literals do not throw, AC6 real-source scan.
Fixture note: a newline-in-hole fixture whose phantom sits only on the line after the newline is green on current code (non-verbatim state resets per line), so the fixture puts the phantom string on line 1 and a second phantom string after the closing `}"` on line 2. That fails on the current code, and also on an implementation that ends the literal at the newline. No assertion weakened.
Gotcha: no existing raw-string tests existed, so raw-string guards were added.

Green: MimVnaRetrieval.Tests 252 (baseline 230), DocsBuilder.Tests 275. Build 0 warnings, 0 errors.

## task-05
Integration verification on feat/hardening-4-7 at c83dfaa:
- `dotnet build MimVnaRetrieval.sln`: 0 errors, 1 warning. The warning is CS8714 in SampleTypes.cs and was already there.
- `dotnet test MimVnaRetrieval.sln`: MimVnaRetrieval.Tests 262/262 (baseline 230), DocsBuilder.Tests 282/282 (baseline 275; -1 merged Swap test, +7 Swap, +1 GitInfo).
- `git diff --stat e15ef3a -- src`: empty.
- pre-commit.sh: clean.

## review-1
Wave review of group 1 (opus, c94d3cd..c83dfaa). No BLOCKING findings; criteria met for tasks 01-04.
- F1 WARNING task-02 PhiScan.cs:246: the quoted-# skip also skips a real header whose first cell is quoted and starts with `#` (`"#id",mrn,...`), so the block's mrn column goes unchecked. The orchestrator reclassifies this as BLOCKING under the Step 2.9 PHI rule (a new silent PHI-guard gap) and will fix it in the review round.
- F2 WARNING task-01 XmlDocCoverage.cs:530-547: with a malformed (unterminated) hole followed by more code, the hole spans later lines instead of ending at the end of the line. Valid C# is unaffected. Deferred.
- F3 NOTE task-01: comments and format clauses with `'` inside holes are not skipped. Deferred.
- F5 NOTE task-03: the rollback catches only IO/UA, so a non-IO exception during rollback skips the restore. Pre-existing. Deferred.
- F6 NOTE task-03: the .old- cleanup swallows only IO/UA, matching the old behaviour. No action.
- F7 NOTE task-02: no `.mimjob` variant of the AC10 quoted-directive count. Deferred.

## review-loop-pass-1
Round: `/code-review high` on PR #8 plus a spec-axis review (opus) against plan.json.
- BLOCKING: F1. A real header whose first cell is quoted and starts with `#` (`"#id",mrn,...`) is skipped, so the block's mrn column goes unchecked (a silent PHI-guard gap; PhiScan.cs FindMrnHeader `if (cells[0].StartsWith('#')) continue;`). The spec decision #5 CR2-1 and the task-02 criterion literally require skipping that line, so any fix contradicts the plan. That makes it a plan bug, and the run is STUCK (Step 2.9.3). No code was patched.
- Deferred, filed as hardening issues: #9 (Blank malformed holes and comments, F2/F3), #10 (Swap rollback non-IO exceptions and restore ordering, F5 and /code-review, pre-existing), #11 (test-precision gaps: F7, Assert.Same, join), #12 (PhiScan prose-block case, spec AC22).
- Spec axis: 34/38 criteria MET. The non-MET ones are covered by F2 (#9) and test precision (#11), and the pre-commit and count evidence was recorded in task-05.

## review-loop-pass-1-fix (/dev continue)
The user picked F1 option 1. A quoted-`#` pre-header line is skipped only when it has no mrn cell; a line with an mrn cell is always the header. Spec decision #5 CR2-1 is amended and the plan metadata records the amendment (criteria text unchanged).
- Red: `A_header_whose_quoted_first_cell_starts_with_a_hash_is_still_the_header_when_it_has_an_mrn_cell` failed with "Assert.Single() Failure: The collection was empty".
- Green: PhiScanTests 34/34. Full run: build has 0 warnings and 0 errors; MimVnaRetrieval.Tests 263, DocsBuilder.Tests 282.
- Class check: FindMrnHeader is the only header routine, shared by Scan and CountMrnColumns, so the scan and the count are both fixed, and the test covers both.

## review-loop-pass-1-verify
The opus verification pass over 13085a9 only: PASS. The rule matches the amended spec, and the new test covers both Scan and CountMrnColumns and was red before the fix. The AC7/AC8/AC9/AC9b/AC10 tests are still meaningful (the Excel directive has no mrn cell, so it is still skipped). Comments match the code, and no other place applies the old rule. No BLOCKING findings are open.
