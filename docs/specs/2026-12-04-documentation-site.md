# Documentation site: user, staff and maintainer docs generated as offline HTML

- **Date:** 2026-12-04
- **Branch:** `feat/user-docs`
- **Status:** REVIEWED (2 review rounds; no blocking findings open)

## Background

The service is nearly ready for its pilot. The code-review pass (R1-R5, then the Medium and Low items) is finished,
and the decisions on the receiver AE and Clinical retention are recorded. All documentation lives in one 434-line
`README.md` that serves every audience at once. The 2026-12-03 repo review found 17 places where it had drifted
from the code: missing settings, stale reconciliation text, missing reason codes. Submitters can't use a repo
README; they need pages on the share they already use. The project owner asked for comprehensive documentation:
HTML documents for users, plus detailed descriptions of everything, including the process.

## Problem and users

| Audience | Who | When they need it |
|---|---|---|
| Submitters | Research coordinators and investigators | Writing a `.mimjob` file, dropping it in the Inbox, reading result CSVs |
| Operators | Admins who install and run the service | Install, upgrade, token rotation, status, cancel, troubleshooting |
| Maintainers | Developers changing the code | Architecture, state machines, schema, MIM API usage, build/test/release |
| Reviewers | IRB, compliance, MIM administrator | PHI flow, access controls, audit trail, what the service does in MIM |

## Status quo and cost

- One README for all audiences. Submitters don't have repo access, so in practice they get nothing.
- No diagrams. The job, request and transfer lifecycles and reconciliation exist only as prose and code.
- Docs drift from code without anyone noticing. The repo review found 4 High, 5 Medium and 8 Low documentation gaps.
- No API-level reference. About 380 public members, plus most internal ones, have no XML doc comments.

## Constraints

- **Safety class:** documentation only, plus comment-only source changes and an install-script copy step. No
  change to selection, matching, transfer or results logic. A wrong statement in the submitter guide could lead a
  submitter to write a job that pulls the wrong studies. The doc-coverage tests and the review rule "docs match
  the code" mitigate this.
- **PHI:** no real MRNs, names, UIDs, dates of birth or accession numbers anywhere in sources, examples, templates
  or generated output. Examples use `SYNTH0001`-style MRNs (letters and digits, valid for the parser, obviously
  fake). Sample UIDs use the reserved example root `1.2.3.4.5.` (never a real org root). Generated pages contain no
  PHI, so `DataRoot\Docs` doesn't add a PHI surface.
- **Infrastructure details** (server names, AE IDs, SQL rights, ACLs, domain accounts) appear only in staff pages.
  A test enforces this (AC14).
- **Offline:** every page must work when opened from `file://` on a Windows UNC share in Edge or Chrome. No CDN,
  no `fetch`/XHR, no ES modules at runtime, and no external URLs needed to render. Links to external sites are
  allowed only as `<a href>`.
- **Toolchain:** only the .NET 10 SDK (pinned in `global.json`). No Python, Node or pandoc.
- **Install script** must stay ASCII and run on Windows PowerShell 5.1 and PowerShell 7.
- **Branding:** OSU Buckeye UX (BUX) v1.6.6, from `U:\CodeRepository\OSU Branding`, used as a vendored subset.
- **Light theme only;** print-friendly.

## Premises (confirmed with the user)

- Markdown is the source; HTML is generated. README stays the hub, and is itself rendered.
- Submitters get only the submitter pages. Staff pages stay in admin-only locations.
- Generated HTML is not committed; it is built on demand.
- An API reference generated from XML doc comments is wanted, covering every public and internal member, and
  missing comments must fail the build. This full scope (about 380 public members plus internals) was confirmed
  after review.

## Approaches considered

- **Hand-written static HTML:** rejected; the user prefers editing markdown.
- **MkDocs / DocFX:** rejected; search and navigation break on `file://` (runtime fetch), and they add Python or a
  DocFX dependency.
- **Pandoc:** rejected; it needs a separate install and gives weak cross-page navigation.
- **Chosen: a small in-repo .NET tool using Markdig.** Needs only the SDK already required, produces
  self-contained pages that work on `file://`, and is fully under our control.

## Design

### Sources (`docs/guide/`, plus `README.md`)

| File | Audience | Site | Takes over README |
|---|---|---|---|
| `README.md` | Hub: what the service is, links to every guide, where to start | staff | (new hub) |
| `docs/guide/index.md` | Submitter landing page: what this is, how to start | user + staff | intro |
| `docs/guide/submitter-guide.md` | Job file reference: every directive and column, validation, submitting | user + staff | §1 |
| `docs/guide/examples.md` | 3 worked job files (closest MR study, all CT in a window, multi-reference patient) with download links | user + staff | — |
| `docs/guide/results.md` | Results walkthrough: every column of each result CSV; every job and request status and reason code | user + staff | §2 statuses, §3 reason codes, §4 |
| `docs/guide/faq.md` | FAQ and common errors: each rejection message and its fix, review reasons, timings | user + staff | §9 (submitter part) |
| `docs/guide/how-it-works.md` | Plain-language process for submitters, with a lifecycle diagram and selection rules | user + staff | §2, §3 (plain) |
| `docs/guide/operator-guide.md` | Install, upgrade, settings (every key), token, status/cancel, monitoring, troubleshooting, manual share setup | staff | §5, §9 |
| `docs/guide/process.md` | Detailed process: intake, planning, retrieval, selection, copy, close-out, results, reconciliation, retries; Mermaid state diagrams; every transfer status | staff | §2, §3, retries |
| `docs/guide/architecture.md` | Components, workers, single-instance lock, DB schema (every table and column), MIM API calls, config validation | staff | — |
| `docs/guide/known-limitations.md` | MIM API behaviour found in testing; items not yet verified, with stable anchors (`#verify-or-group`, `#verify-event-rules`, `#verify-retention`, `#verify-reconciliation`, `#verify-multi-job-ids`) | staff | §6, §7 |
| `docs/guide/security.md` | PHI flow (diagram), folder ACLs, token storage, every audit event type, accepted risks and decisions | staff | §8 |
| `docs/guide/development.md` | Build, test (incl. LocalDB), docs build, release and deploy steps, release checklist | staff | build notes |
| Records (rendered) | `docs/review/*.md`, `docs/triage/*.md`, `docs/pilot/*.md` rendered under a "Records" section | staff | — |
| API reference (generated) | Every public and internal type and member, from XML docs | staff | — |

Every README section has a destination (last column), and every fact keeps one home. The README build/test
commands move to `development.md`; the README only links to them. `docs/pilot/2026-12-04-pilot-run-sheet.md`
switches its "README §7.x" references to `known-limitations.md#verify-…` links.

### Copied files (not rendered)

The manifest's `copy` list names files copied byte-for-byte into a site. Links to them are valid links:

- `examples/*.mimjob` and `docs/templates/job-template.csv`, into both sites under `downloads/`.
- `docs/api/assistant.html` (vendor MIM Assistant API spec), into the staff site under `vendor/`. It's labelled
  as the vendor's spec, not this service's API. `assistant.yaml` stays in the repo only.

A link from a page to a repo file that's neither rendered nor copied into that page's site is a build error.

### Templates and examples

- `docs/templates/job-template.csv`: directive lines pre-filled with `<placeholder>` values, the header row, and
  two `SYNTH` rows. A guide section covers filling it in Excel with columns set to Text, and saving as
  "CSV UTF-8" with the `.mimjob` extension.
- `examples/*.mimjob`: the existing example switches to `SYNTH` MRNs and a placeholder `--owner`. Its comment
  naming the receiver AE (`OSU_RAD -> MIM-RECEIVER receiver`) is reworded without the server name, because
  examples are copied to the user site (AC14). New worked examples sit alongside it.

### Generator (`tools/DocsBuilder`)

- Console project in the solution. Markdig with the advanced extensions (tables, pipe tables, auto-identifiers,
  task lists).
- Input: a manifest (`docs/guide/site.json`) listing rendered pages (source path, output path, title, order,
  section, sites) and copied files (source, site, target path). Output paths are explicit, so the two
  `README.md` files can't collide: root → `readme.html`; `docs/triage/README.md` → `records/triage/index.html`.
  Records go under `records/<folder>/`. Duplicate output paths are a build error.
- Output: `artifacts/docs/user/` and `artifacts/docs/staff/` (git-ignored). Each is a self-contained folder:
  HTML pages, `assets/` (CSS, fonts, logos, favicon, `mermaid.min.js`), `downloads/`, and on staff `vendor/` and
  `api/`, with relative links only.
- Each page has the OSU navbar strip, a header reading "MimVnaRetrieval · Radiation Oncology", sidebar navigation
  (pages for that site only), an in-page contents list built from headings, the content, and a footer reading
  "Built YYYY-MM-DD from <short commit>". The commit comes from `git rev-parse --short HEAD`; if git isn't
  available or the tree isn't a repo, the footer shows "from unknown commit" and the build still succeeds.
- Links between markdown files (`foo.md#x`) are rewritten to `foo.html#x`. A link to a page not in the target
  site is a build error, so a user page can never link to a staff page.
- ```` ```mermaid ```` blocks become `<pre class="mermaid">`, rendered by the vendored Mermaid loaded with a
  classic `<script src="assets/mermaid.min.js">` (no `type="module"`), `startOnLoad`, and BUX colours.
- API reference: reads `MimVnaRetrieval.xml` (the compiler's doc file), groups members by type and namespace,
  renders summaries, params, returns, remarks and `<see cref>` links, and writes `api/*.html` to the staff site
  only.
- Exit code is non-zero on a broken internal link or anchor, a missing page, a cross-site link, a missing copy
  source, or a missing XML doc file. The build writes to a temp folder and swaps it in only on success.
- Run with: `dotnet run --project tools/DocsBuilder -- --out artifacts/docs`.

### Branding (vendored subset, `docs/branding/`)

- From BUX: the `osu-navbar.svg` navbar, the horizontal gray logo, the favicon, Buckeye Sans (Regular, SemiBold,
  Bold) and Buckeye Serif (Bold) `.woff2`.
- `docs/branding/README.md` records the source path, the BUX version (v1.6.6), and that use is limited to OSU
  internal documentation.
- `docs/branding/docs.css` is a small stylesheet using BUX values: scarlet `#BA0C2F`, gray `#A7B1B7`, the shade
  scale `#3F4443`/`#212325`, and the BUX font stacks, with system-font fallback. Print styles hide the navigation.

### Mermaid

- `docs/vendor/mermaid/mermaid.min.js` is the IIFE/UMD build (`dist/mermaid.min.js`) at a pinned version from the
  npm registry, with its `LICENSE` (MIT) and a `VERSION` file holding the version and SHA-256. A test checks the
  file's hash against `VERSION`.

### XML docs enforcement

- `MimVnaRetrieval.csproj`: `GenerateDocumentationFile=true`;
  `<WarningsAsErrors>$(WarningsAsErrors);CS1591;CS1573;CS1574</WarningsAsErrors>` (missing comment, missing
  param tag, broken cref).
- Positional records document each parameter with `<param>` on the type. That counts as documenting the
  generated property.
- The internal-coverage test (`XmlDocCoverageTests`) reflects over the assembly. A member **counts** when it is
  declared in the assembly and its effective accessibility is public, internal, protected or protected internal
  (public members of internal types count). It is **excluded** when it is any of:
  - compiler-generated (`[CompilerGenerated]` on the member or its type, or a name containing `<`). This covers
    record-synthesized `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `Deconstruct` and `<Clone>$`; they
    are not excluded by name, so hand-written overrides still count;
  - a property/event accessor (`IsSpecialName`), except declared operators;
  - an enum's `value__`;
  - the top-level-statements `Program` type and its members (excluded by name: documenting it would need a code
    change);
  - a parameterless constructor with no XML entry on a type that declares no other constructor (known blind spot:
    reflection can't tell an implicit default constructor from an explicit one).

  A **positional record property** is a property whose name matches a parameter of the record's primary
  constructor. It counts as documented only if the type's XML entry has a `<param name>` for that parameter. This
  closes the gap where CS1573 doesn't fire because no `<param>` exists, and CS1591 doesn't apply to internal
  records.
- A small doc-ID builder maps reflection members to XML IDs (`T:`, `M:` with `#ctor`, parameter type lists,
  generic arity `` `1 ``/``` ``1 ```, nested types with `.`; `P:`, `F:`, `E:`). It is unit-tested on a sample of
  each member kind.
- Comments describe the code's behaviour; they don't change it. No non-comment changes to `src/` except the
  csproj properties.

### Doc-coverage tests (`tests/MimVnaRetrieval.Tests/DocsCoverageTests.cs`)

Each fails and lists what's missing. "Appears" means one of these, not a substring:
- **token:** whole-word match of the backtick-wrapped value (`` `COMPLETED` `` doesn't match
  `` `COMPLETED_WITH_ISSUES` ``);
- **table cell:** the first cell of a table row is the backtick-wrapped value.

1. **Settings:** every public settable property of each options class in `Options.cs` (computed get-only ones,
   such as `ServiceOptions.DataFolders`, are excluded) appears as a table cell in `operator-guide.md`, written
   `Section:Key` (e.g. `Service:InboxPath`, `MimApi:BaseUrl`).
2. **Statuses:** every `JobStatus` and `RequestStatus` constant appears as a table cell in `results.md`; every
   `TransferStatus` constant as a table cell in `process.md`.
3. **Reason codes:** every reason-code literal in `SelectionEngine.cs` appears as a table cell in `results.md`.
   The literal set is checked against a hard-coded expected list in the test. A new literal not in the list fails
   with "add it to the docs and to the expected list".
4. **Audit events:** the expected set is the union of:
   - literals passed to `AuditAsync`;
   - `'X'` values inside `INSERT INTO mvr.AuditEvent` SQL (e.g. `CANCEL_REQUESTED`);
   - `JOB_` + each terminal `JobStatus` (`JOB_COMPLETED`, `JOB_COMPLETED_WITH_ISSUES`, `JOB_CANCELLED`, as built
     in `Orchestrator`).

   Each appears as a table cell in `security.md`. As in 3, the scanned set is compared to a hard-coded expected
   list, so a new event or a scan miss fails.
5. **CLI commands:** the private `Cli.Commands` array, read by reflection (`NonPublic | Static`), appears in
   `operator-guide.md` as tokens. `help`, `--help` and `-h` count as one entry: any of them satisfies all three.
6. **Directives:** the private `KnownDirectives` set, read by reflection, appears in `submitter-guide.md` as table
   cells (`--name`).
7. **Result columns:** the two header literals in `ResultWriter.cs` (the `request_id,line,…` and
   `request_id,study_date,…` lines), split on commas, appear as table cells in `results.md`. If either literal
   can't be found, the test fails rather than passing empty.
8. **Rejection messages:** a corpus of bad job files under `tests/MimVnaRetrieval.Tests/DocsCorpus/` covers each
   rejection path: `Decode` (UTF-16, invalid UTF-8, oversize), `Parse` (each directive and row error), and the
   location errors produced by the public static `LocationResolver.Resolve(...)` (Mim.cs). The three literal
   `IntakeWorker` messages (internal error, file too large, identical file already submitted) are fixed entries
   in the fragment table, located by a source-literal check, because intake has no seam that reaches them
   without SQL. Each message is
   normalised by stripping `Line n: ` and the interpolated values, using the fragment table in the test. Each
   fragment appears in `faq.md`. The corpus must produce every fragment in the table, so the corpus and the table
   can't drift apart.
9. **PHI in sources:** for every `.mimjob`, `.csv` and fenced `csv`/`text` block in `docs/`, `README.md` and
   `examples/`:
   - every value in an `mrn` column (found via the header row) must start with `SYNTH` (case-insensitive) or be a
     template `<placeholder>`;
   - across **all** markdown (prose, tables and code blocks) and those files, no UID-shaped string
     (`\b\d+(\.\d+){5,}\b`) unless it starts with `1.2.3.4.5.` (sample root) or `1.2.840.10008.` (DICOM standard
     OIDs, e.g. transfer syntaxes). Version numbers and IP addresses have too few groups to match;
   - across all markdown, no `MRN[:\s]+<value>` where the value has 5+ letters/digits including a digit, unless
     it starts with `SYNTH`;
   - no date labelled DOB/birth.

   The same checks run over the generated output (AC10): rendered pages and downloads in both sites. Staff
   `vendor/` (the byte-for-byte third-party copy) is excluded.
10. **Examples parse:** every `examples/*.mimjob`, and the template with `<placeholder>` values replaced from a
    fixed substitution table in the test, parse with `JobFileParser.Parse` with zero errors. The test supplies
    options with allow-lists containing the example destinations and locations.

### Deployment (`deploy/install-service.ps1`)

- New optional `-DocsDir` parameter (the `artifacts/docs` folder).
- Before `Stop-Service` or any copy, the script validates:
  - `-DocsDir` has both `user\index.html` and `staff\index.html`;
  - `-SubmitterGroup` is given (required with `-DocsDir`).

  On failure it stops with nothing changed.
- `DataRoot\Docs`:
  - created if missing;
  - ACL set before copying: inheritance removed, Administrators/SYSTEM full control, service account read,
    submitter group RX (applied with `(OI)(CI)` so copied files inherit);
  - contents replaced by removing `Docs\*` (the folder itself kept), then copying `user\*`.
- `InstallDir\docs`:
  - explicit ACL (Program Files inherits Users: read today): inheritance removed, Administrators/SYSTEM full
    control, service account read;
  - contents replaced the same way from `staff\*`.
- Without `-DocsDir`: prints a warning that docs weren't deployed, and continues.
- Creating the SMB share is unchanged: a manual step, documented in the operator guide. The guide names
  `DataRoot\Docs` as the folder submitters open.
- `development.md` release steps: publish service → build docs → install with `-PublishDir` and `-DocsDir`.
- The ACL and copy logic lives in a `MimVnaInstall.psm1` helper, with Pester tests in
  `tests/deploy/MimVnaInstall.Tests.ps1`.

## Acceptance criteria

1. `dotnet run --project tools/DocsBuilder -- --out <dir>` exits 0 and produces `<dir>/user/index.html` and
   `<dir>/staff/index.html`.
2. The user site contains only pages and copies flagged `user`. No file in `<dir>/user` links to a page absent
   from the user site. Tested by building into a temp folder.
3. No generated HTML references `http://` or `https://` in `src`, `<link href>`, CSS `url()` or `@import`, and no
   `<script type="module">`. External URLs appear only in `<a href>`. Tested.
4. Every internal link and anchor in the generated output resolves to an existing file and id. Tested.
5. Every page includes the navbar SVG, the "MimVnaRetrieval · Radiation Oncology" header, and a footer matching
   `Built \d{4}-\d{2}-\d{2} from (\w{7,}|unknown commit)`. Tested.
6. Mermaid blocks render as `<pre class="mermaid">`, and every page with a diagram (only those) loads
   `assets/mermaid.min.js` through a relative classic script tag. Tested. The vendored file's SHA-256 matches `VERSION`. Tested.
7. A public member without an XML comment, a missing `<param>`, or a broken cref fails `dotnet build`. A test
   checks the csproj properties. `XmlDocCoverageTests` fails for an undocumented internal member, and its rule
   and doc-ID builder are unit-tested.
8. The staff site has an API page for every type that `XmlDocCoverageTests` counts. Tested.
9. Doc-coverage tests 1-10 pass on the finished docs.
10. All examples and the template parse cleanly (test 10). The PHI checks (test 9) pass on sources and on the
    generated output.
11. `install-service.ps1 -DocsDir`:
    - deploys user pages to `DataRoot\Docs` (submitter RX, no inheritance) and staff pages to `InstallDir\docs`
      (no Users access);
    - refuses a missing `user`/`staff` folder, or a missing `-SubmitterGroup`, before stopping the service;
    - warns and continues without `-DocsDir`.

    Pester-tested at the helper level. The script stays ASCII and parses under PS 5.1 (existing test).
12. README hub. Tested:
    - at most 120 lines;
    - links every manifest page in the staff site;
    - no README heading text equal to a heading in any guide;
    - no fenced code block (commands live in `development.md`).
13. The existing test suite and `dotnet build` still pass. No non-comment change in `src/` beyond the csproj doc
    properties. Checked in review against the diff.
14. No `*.html` file under `<dir>/user` and no file under `<dir>/user/downloads` contains `MIM-RECEIVER`
    (case-insensitive), the `DefaultStagingAe` GUID from `appsettings.json`, or a `DOMAIN\account` pattern
    (`\b[A-Z][A-Z0-9-]+\\[\w$.-]+`, matched case-sensitively). Assets (JS, CSS, fonts) are not scanned. User
    pages show the share path as a placeholder (`\\<server>\<share>\Docs`). Tested.
15. `known-limitations.md` has the five `#verify-…` anchors. The pilot run sheet links to them and no longer says
    "README §7". Tested by the link checker (AC4) and a text check.

## Failure handling

- **Broken link or anchor, missing page or copy source, cross-site link, or missing XML doc file:** the generator
  exits non-zero with file and line, leaving no partial output (temp folder + swap).
- **Mermaid syntax error:** fails only in the browser, where Mermaid shows its error box. Tests only check that
  blocks are emitted. The release checklist in `development.md` has the owner open the staff and user sites from
  the UNC share, not a local drive, before release.
- **Install with a bad `-DocsDir` or no `-SubmitterGroup`:** the script stops before changing anything.
- **Docs drift:** the coverage tests fail the build and name the missing item.
- **Git unavailable during the docs build:** the footer says "unknown commit"; the build continues.

## Delivery and validation

- Merged to `master` through `/dev`. First deployment with the pilot install. The project owner opens the user
  site from the share in Edge and confirms that the look, navigation and diagrams render.
- New dependencies: Markdig (tools project only, not shipped with the service) and the vendored Mermaid
  (`docs/vendor`). Both are flagged in the completion report.
- Effort: the XML doc pass over about 380 public members plus internals is the largest task, and is split by
  source file in the plan.

## Open questions

- None outstanding.

## Reviewer Concerns

- Plan review (user decisions): the PHI 'MRN <value>' rule requires a digit, and the vendor copy is excluded
  from the output scan; Mermaid (12.4.1, 5.7 MB) loads only on pages with diagrams.
- Round 2: 3 should-fix items (no intake seam for test 8, gaps in the XML-doc exclusion rule, AC14 scanning
  assets) and 4 minor ones, all applied. No judgment calls. Expect some CS1574 churn on external crefs during the
  XML doc pass.
- Round 1 (15 findings): all applied. Judgment calls decided by the user:
  - full XML-doc scope;
  - §6 and §7 move to a new known-limitations page;
  - records are rendered and the vendor spec copied;
  - staff docs are locked down, and creating the share stays manual.
