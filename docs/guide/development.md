# Development

This page is for maintainers: prerequisites, the layout of the solution, how to build and test, how the documentation
is built and kept in step with the code, and how to release. For what the code does see the
[architecture](architecture.md) and [the process](process.md); for installing see the [operator guide](operator-guide.md).

## Prerequisites

| Need | Why |
|---|---|
| The .NET 10 SDK | `global.json` pins SDK `10.0.100` with `rollForward` set to `latestFeature`, so any later 10.0 feature band works. This is the only toolchain: there is no Python, Node or pandoc. |
| Windows | The service targets `net10.0-windows` (DPAPI, Windows service, Event Log). |
| SQL Server LocalDB | The test suite creates throw-away databases on `(localdb)\MSSQLLocalDB`. |
| Windows PowerShell 5.1 with Pester 3.4 | The deploy tests. Pester 3 ships with Windows PowerShell 5.1. |
| Edge or Chrome | To look at the generated documentation. |

## Solution layout

`MimVnaRetrieval.sln` holds all of the projects below.

| Path | What it is |
|---|---|
| `src/MimVnaRetrieval` | The service (a worker project with `win-x64` and framework-dependent output). `appsettings.json` is copied next to it. |
| `tests/MimVnaRetrieval.Tests` | xUnit tests of the service. `LocalDbFixture.cs` creates the database. The `XmlDocs` folder holds the XML-documentation coverage checker and its tests. |
| `tools/DocsBuilder` | The generator that turns Markdown into the two offline sites, with Markdig. Not shipped with the service. |
| `tests/DocsBuilder.Tests` | Tests of the generator. |
| `tests/deploy` | Pester tests of the install helpers (`MimVnaInstall.Tests.ps1`). |
| `sql` | `001_create_schema.sql` (baseline), `002_hardening.sql`, `003_transfer_recovery.sql` and `004_attempt_ledger.sql` (migrations). |
| `deploy` | `install-service.ps1` and its helper module `MimVnaInstall.psm1`. Both must stay ASCII. |
| `docs/guide` | The guide pages (Markdown) and `site.json`, the manifest of pages and copied files. |
| `docs/branding`, `docs/vendor/mermaid` | Vendored branding (OSU BUX subset) and a pinned Mermaid build. |
| `docs/review`, `docs/triage`, `docs/pilot` | Records, rendered under "Records" in the staff site. See below. |
| `docs/api` | The vendor's MIM Assistant API specification (`assistant.yaml` and `assistant.html`). It describes MIM, not this service. |
| `examples`, `docs/templates` | Example job files and the CSV template, copied into both sites as downloads. |
| `artifacts` | Generated output. Git-ignored. |

## Build

```powershell
dotnet build MimVnaRetrieval.sln
```

The build must finish with exit code 0 and no warnings about missing documentation. The service project generates its
XML documentation file, and a missing comment, a missing `<param>` or a broken `<see cref>` (compiler warnings CS1591,
CS1573 and CS1574) is an error, so a new public member needs a comment before it builds.

## Test

```powershell
dotnet test MimVnaRetrieval.sln
powershell.exe -NoProfile -Command "Invoke-Pester -Path tests/deploy"
```

- **LocalDB.** Tests that touch SQL use `LocalDbFixture` (`tests/MimVnaRetrieval.Tests/LocalDbFixture.cs`). It connects to
  `(localdb)\MSSQLLocalDB` with Windows authentication, creates a database named `MimVnaTest_<guid>`, applies every
  script in `sql/` in name order exactly as a deployment would (so the baseline and the migration are both tested),
  and drops the database afterwards. All seeded data is synthetic. If LocalDB is not installed, the SQL-backed tests fail;
  install it with the "SQL Server Express LocalDB" feature of Visual Studio or the SQL Server Express installer, and check
  that `sqllocaldb info` lists `MSSQLLocalDB`.
- **Pester.** Run the deploy tests under Windows PowerShell 5.1 (the command above). Under PowerShell 7 the Pester 3
  `Should Throw` assertions fail. No test runs a real `icacls` or touches a real ACL: the commands are mocked.
- **Filters.** Run part of the suite with `dotnet test MimVnaRetrieval.sln --filter <name>`. To check XML comments in one
  source file only, set `XMLDOC_SLICE` to the file names (for example `XMLDOC_SLICE=Mim.cs,Repository.cs`) and filter on
  `XmlDocSlice`.
- **CI.** The workflow `.github/workflows/ci.yml` runs both commands above on a GitHub Windows runner for every pull
  request and every push to `main`. The runner image supplies the .NET 10 SDK, LocalDB and Pester 3.4, so the workflow
  installs nothing. It imports Pester 3 by version, because the image also has Pester 5, and it fails the run when a
  deploy test fails. Its `Build and test` check is required on `main`, so a pull request cannot be merged until it is
  green. Still run both commands locally before merging a change, and give the pass counts in the pull request.
- **Conventions.** Pure logic (parsing, planning, selection) has no I/O and is tested directly. State changes in
  `Repository` are compare-and-swap updates and have tests against LocalDB. Tests and examples use only made-up data: MRNs
  that start with `SYNTH`, and UIDs under the reserved root `1.2.3.4.5.`.

## Build the documentation

```powershell
dotnet run --project tools/DocsBuilder -- --out artifacts/docs
```

This reads `docs/guide/site.json` and writes two self-contained folders, `artifacts/docs/user` and
`artifacts/docs/staff`. The staff site also holds `api/` (the API reference, generated from the compiler's
`MimVnaRetrieval.xml`) and `vendor/` (a copy of the vendor specification). Options: `--out` (required), `--root` (the
repository root; default: the folder holding `MimVnaRetrieval.sln`), `--manifest` (default `docs/guide/site.json`) and `--xml` (the compiler's XML doc file for the API reference;
default `MimVnaRetrieval.xml` next to `DocsBuilder.dll`, which `dotnet run` builds; missing or malformed is a build
error).

- Exit code 0 means success; 1 means build errors, printed as `file:line: message` (a broken link or anchor, a missing
  page or copy source, a link from one site to a page that is not in it, an external resource in a page); 2 means bad
  arguments. The build goes into a temporary folder and replaces the old output only on success.
- Every page works from `file://` on a UNC share: no external resources, no scripts that fetch, and relative links only.
  Mermaid diagrams use a vendored, pinned build that a page loads only if it has a diagram.
- A link between pages is written as a relative `.md` link (`results.md#request-statuses`); the generator rewrites it. A
  link to a repository file that is neither a rendered page nor a copied file is a build error, so name source files in
  backticks instead of linking them.

## Documentation rules

- **Markdown is the source; the code is the truth.** Where this documentation and the code differ, fix the
  documentation. A wrong statement in the submitter guide could lead to a job that pulls the wrong studies.
- **Audiences.** The six user pages (`index`, `submitter-guide`, `examples`, `results`, `faq`, `how-it-works`) go to both
  sites. The staff pages (operator guide, process, architecture, known limitations, security, development), the
  records and the API reference go to the staff site only. Server names, AE IDs, SQL rights, ACLs and domain accounts
  appear only in staff pages; a test checks that the user site contains none of them.
- **No PHI.** No real MRNs, names, UIDs, accession numbers or other personal data anywhere. MRNs in examples start with
  `SYNTH`; sample UIDs start with `1.2.3.4.5.`. Tests scan all Markdown, the examples, and the generated pages.
- **Typography.** Write every command-line flag in backticks. Outside backticks the generator turns two hyphens into an
  en dash and straight quotes into curly ones.
- **Headings and anchors.** Auto-generated heading IDs are used for links. The five items in
  [known limitations](known-limitations.md#not-yet-verified-test-before-production-use) have explicit IDs
  (`{#verify-or-group}` and so on) that the pilot run sheet links to; do not rename them.
- **XML documentation is enforced.** Every public and internal member needs a comment. A test reflects over the assembly
  and fails for an undocumented internal member, and the build fails for a public one.
- **Coverage tests.** These tests fail, and name what is missing, when the documentation drifts from the code. "Appears" means a
  whole-word backtick token, or a table row whose first cell is the backtick-wrapped value. Never a bare substring.

  | Check | What must appear, and where |
  |---|---|
  | Settings | Every public settable property of the options classes, as `Section:Key`, in the settings table of the operator guide. |
  | Statuses | Every job and request status in the results guide; every transfer status in [the process](process.md#transfer). |
  | Reason codes | Every reason code in the selection engine, in the results guide (and the list is fixed in the test). |
  | Audit events | Every audit event type, in [security](security.md#audit-events) (and the list is fixed in the test). |
  | Commands | Every command-line command, in the operator guide. |
  | Directives | Every job file directive, in the submitter guide. |
  | Result columns | Every result file column, in the results guide. |
  | Rejection messages | Every message that rejects a file, in the FAQ. |
  | PHI | No real-looking MRN or UID, and no personal date in sources or generated pages. |
  | Examples | Every example file and the template parse with no errors. |

  When you add a setting, status, reason code, audit event, command, directive or column, add it to the documentation and,
  where the test keeps an expected list, to that list. Do not weaken a test to make it pass.
- **README** is a short hub: at most 120 lines, links every staff page, repeats no guide heading, has no code blocks. Commands
  live on this page.

## Release steps

1. **Check the tree.** Build and run every test (above). Fix anything red.
2. **Check the database scripts.** If the schema changed, add a new numbered migration that is safe to re-run, and let the
   test fixture apply it (it applies every script). Never edit `001`.
3. **Update the documentation** for everything that changed: the settings table, statuses, audit events, known limitations,
   and any directive. Update `<Version>` in `src/MimVnaRetrieval/MimVnaRetrieval.csproj` if the release is versioned.
4. **Publish the service:**

   ```powershell
   dotnet publish .\src\MimVnaRetrieval -c Release -o .\publish
   ```

5. **Build the documentation:**

   ```powershell
   dotnet run --project tools/DocsBuilder -- --out artifacts/docs
   ```

6. **Migrate the database** on the target: run `sql\002_hardening.sql` and any newer script **before** starting the new
   version.
7. **Install** on the target server, as an administrator, with both the published service and the docs:

   ```powershell
   .\deploy\install-service.ps1 -PublishDir .\publish -ServiceAccount '<DOMAIN>\<gMSA>$' `
       -GroupManagedServiceAccount -SubmitterGroup '<DOMAIN>\<submitter group>' -DocsDir .\artifacts\docs
   ```

   `-DocsDir` needs `-SubmitterGroup`. The script keeps the installed `appsettings.json`, so add any new keys by hand (see the
   [operator guide](operator-guide.md#upgrade)).
8. **Start** the service and run the checklist below.

### Release checklist

- [ ] `dotnet build MimVnaRetrieval.sln` exits 0, with no documentation warnings.
- [ ] `dotnet test MimVnaRetrieval.sln` passes, including the documentation coverage tests.
- [ ] `Invoke-Pester -Path tests/deploy` passes under Windows PowerShell 5.1.
- [ ] The documentation build exits 0 and produced both `artifacts/docs/user/index.html` and `artifacts/docs/staff/index.html`.
- [ ] New settings appear in the operator guide's settings table; new audit events appear in security; changed behaviour is in
      the process page and in known limitations.
- [ ] The migration ran on the target database before the new version started.
- [ ] `install-service.ps1` ran with `-PublishDir` and `-DocsDir` and printed no warning that docs were not deployed or that docs deployment failed.
- [ ] `MimVnaRetrieval.exe locations` lists the allow-listed names, and the service log shows `Intake watching`.
- [ ] **Open both sites from the UNC share, not from a local drive.** Open the user site at
      `\\<server>\<share>\Docs\index.html` from a submitter's machine, and the staff site from a UNC path as an administrator
      (for example `\\<server>\c$\Program Files\MimVnaRetrieval\docs\index.html`), in Edge and in Chrome. Pages must look right
      and the navigation, fonts and footer must work.
- [ ] **Check that the Mermaid diagrams render.** A syntax error shows only in the browser, as an error box, and the tests
      cannot see it. Look at every page with a diagram: [how it works](how-it-works.md), [the process](process.md),
      [architecture](architecture.md) and [security](security.md).
- [ ] As a submitter, drop a small job file in a non-production destination and read the results.
- [ ] The pilot items still open in [known limitations](known-limitations.md#not-yet-verified-test-before-production-use) are
      either done or accepted for this release.

## Records

These documents are rendered under "Records" in the staff site.

| Record | What it is |
|---|---|
| [Repository review, 2026-12-03](../review/2026-12-03-repo-review.md) | The full review of the repository, with the owner's decisions of 2026-12-04. |
| [Code review, 2026-12-03](../review/2026-12-03-code-review.md) | The earlier code review and process evaluation (findings H1 to H4, M1 to M12, L1 to L9, and the questions about the process). |
| [Triage notes](../triage/README.md) | Root-cause notes for the top five findings (R1 to R5) and how each was fixed. |
| [Pilot run sheet, 2026-12-04](../pilot/2026-12-04-pilot-run-sheet.md) | The pilot checks and their results: several series per copy request, reconciliation and a job file saved by Excel, all passed on 2026-12-07. |
