# Spec: close the documentation-site deferred follow-ups (2026-12-05)

Source: `docs/plans/documentation-site/findings.md`, section "Deferred" and the review sections it points to
(review-group-1, review-group-2, review-group-3, review-group-4, pre-merge CR/SP list).

## Goal

Fix every deferred item that can be done without real MIM, SQL production data or patient data. The service code
(`src/`) is not changed, so the job-file parser, the selection engine and the transfer code keep their current
behaviour.

## In scope

| ID | Area | Change |
|---|---|---|
| CR-3 | `tools/DocsBuilder/SiteBuilder.Swap` | If a placed new site cannot be moved aside during a rollback, delete it in place and still restore the old site. If both fail, report the leftover as today. |
| G2a-2 | DocsBuilder link check | A relative `href` in raw HTML (`<a href>` in a Markdown page) is checked: a same-page `#anchor` must exist; any other relative target is a build error that says to use Markdown link syntax, because raw HTML links are not rewritten. External http/https/mailto stay allowed. |
| G2a-3 | DocsBuilder offline scan | Already covered for `srcset`/`imagesrcset` and `data=`; add the missing tests (`<object data>`, `<embed src>`, `<source srcset>`) so the behaviour is pinned. No code change unless a test fails. |
| G2a-4 | `GitInfo.ShortCommit` | A bare executable name (`git`) is resolved only from absolute directories in `PATH` (with `PATHEXT` on Windows), never from the current directory or the app directory. If it is not found, the footer says `unknown commit`. An absolute `GitExecutable` is used as given. |
| G3-5 | API reference signatures | Explicit interface implementations of generic interfaces render with `<T>` (not `{T}`), user-defined operators render as `operator +` and so on (conversion operators as `implicit operator T`/`explicit operator T`), and function-pointer types render as `delegate*<...>` instead of a raw doc-ID form. |
| G1-3 | `XmlDocCoverage.TypesDeclaredIn` (test helper) | Match by namespace and enclosing type as well as name, so a type of the same name in another namespace or file is not pulled into a slice. |
| G1-4 | `XmlDocCoverage.PositionalRecordProperties` | A record is positional only when it has a compiler-generated `Deconstruct`; the primary constructor is the one whose parameter names and types match that `Deconstruct`'s out parameters. Other constructors no longer exempt properties. |
| G1-5 | doc-ID builder | New test: every `<member name="...">` in the compiler-produced `MimVnaRetrieval.xml` equals the ID that `DocId` builds for the matching reflected member (and the reverse for every documented checked member). |
| G4-6 | DocsCoverage Test 8 | The parts of a `...`-split fragment must all appear in the same FAQ table row. |
| G4-7 | DocsCoverage Test 2 | Each scanned status set (JobStatus, RequestStatus, TransferStatus) must be non-empty, so a broken scan cannot pass vacuously. |
| G4-8 | DocsCoverage Test 7 | Read `ResultWriter.cs` through `CodeOf` (comments stripped), like the other tests. |
| G4-9 | PHI scan (Test 9) | Also scan `tools/DocsBuilder/README.md` (if present) and the test rejection corpus (`DocsCorpus`, `.txt` files scanned as job files; its deliberately bad values allow-listed by file and value). Job examples written inline in the docs (any fenced block whose first non-blank line is `#!MIMJOB v1`) are parsed by the real job-file parser and must parse without errors (placeholders substituted as Test 10 does). |
| G4-10 | DocsCoverage Test 10 | Parser warnings fail the test too (an example must parse cleanly). The placeholder check catches any `<...>` token and `TODO`/`TBD`/`XXX`, not only the current list. |
| G4-11 | PHI scan mrn rule | In `.mimjob`/`.csv` files and job blocks, the mrn header is the first line that is not blank, not a `#` comment and not a `#MIM` directive. A later line that happens to have an `mrn` cell is not taken as a header. |
| G4-12 | PHI scan of the built site | Test over the built HTML that scans attribute values, HTML comments and `<script>` contents (not only text), with the same UID/MRN/DOB rules. Vendored third-party files (`assets/mermaid.min.js`, `vendor/assistant.html`) are skipped by name. |
| SP-1 | `docs/api/README.md` | State that `vendor/assistant.html` loads Redoc and fonts from a CDN, so it needs internet access. |
| SP-2 | `SiteBuildTests` | The AC3/5/6/PHI tests skip only the byte-for-byte copy `vendor/assistant.html`, not the rendered `vendor/index.html`. |
| SP-3 | `SiteBuildTests` | The external-resource test also scans `assets/docs.css` for `url(//...)`/`url(http...)` and `@import`. |
| - | `docs/triage/README.md` | Remove "The repository has no GitHub remote"; say the notes predate the GitHub remote and stay as the record. |

## Out of scope

- Pilot Tests A and C, CR-2 (Excel stops padding): need real MIM / real Excel files.
- CR-1 leftover (unquoted comma plus empty last column in an Excel-padded file): a parser rule decision for the user.
- SP-4/5/6: intentional, no action.
- Any change in `src/`.

## Guardrails

- Every new or tightened test is run red against the unfixed code before the fix
  (`[[fix-removes-test-failure-inducer-vacuous-green]]`). Where a test pins behaviour that already works (G2a-3), say
  so in findings and show it fails when the check is removed.
- No test is weakened, skipped or deleted. If a tightened check finds a real doc problem, fix the doc.
- No real PHI in tests: synthetic values only (`SYNTH...`, `1.2.3.4.5...`).
