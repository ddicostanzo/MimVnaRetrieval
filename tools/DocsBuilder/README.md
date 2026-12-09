# DocsBuilder

Builds the offline documentation sites (`user` and `staff`) from Markdown and a manifest.

    dotnet run --project tools/DocsBuilder -- --out artifacts/docs [--root <dir>] [--manifest <path>] [--xml <path>]

- `--out` (required): output folder. `user/` and `staff/` are written below it. Other files in it are left alone.
- `--root`: repository root. Default: walk up from the current directory to the folder holding `MimVnaRetrieval.sln`.
- `--manifest`: default `<root>/docs/guide/site.json`.
- `--xml`: the compiler's XML doc file for the API reference. Default `AppContext.BaseDirectory/MimVnaRetrieval.xml`,
  i.e. next to `DocsBuilder.dll`. A missing or malformed file is a build error that names the path.
- Exit code 0 ok, 1 build errors (printed as `file:line: message` on stderr), 2 bad arguments.

Branding comes from `<root>/docs/branding`, Mermaid from `<root>/docs/vendor/mermaid/mermaid.min.js`.
The build goes into `<out>.tmp-<guid>` and replaces `<out>/user` and `<out>/staff` only when it succeeds.

## Manifest (`site.json`)

All source paths are relative to the repository root. Output paths are relative to the site folder, use `/`,
have no `..`, and may not start with `assets/`.

```json
{
  "pages": [
    {
      "source": "docs/triage/README.md",
      "output": "records/triage/index.html",
      "title": "Triage record",
      "section": "Records",
      "order": 20,
      "sites": ["staff"]
    }
  ],
  "copies": [
    {
      "source": "examples/closest-mr-study.mimjob",
      "sites": ["user", "staff"],
      "target": "downloads/closest-mr-study.mimjob"
    }
  ]
}
```

- `pages[]`: `source` (Markdown file), `output` (must end in `.html`), `title` (sidebar label and `<title>`),
  `section` (sidebar group heading; empty = no heading), `order` (integer), `sites` (`user` and/or `staff`).
- `copies[]`: files copied byte-for-byte. `source`, `target`, `sites`. A single `"site": "staff"` is accepted in place
  of `sites`. Single files only (no globs).
- The sidebar lists only the pages of that site, grouped by `section`. Groups are ordered by their lowest `order`
  and pages by `order` (ties by title).
- Errors: unknown site name, missing source file, duplicate output path within one site (pages and copies share the
  namespace), the same source listed twice for one site, a bad output path.

## Link rules

- `foo.md#x` between pages becomes the target's `output` path (relative to the current page's output) plus `#x`.
- A link to a copied file becomes its `target` (relative). Fragments on copies are kept, not checked.
- The target must be a page or copy in the SAME site: otherwise `link to <repo path> is not in the <site> site`.
- `#x` (alone or on a page link) must be a heading id in the target page. Auto-identifiers and explicit `{#id}` both count.
- `http`, `https` and `mailto` links are left alone. They are allowed in `<a href>` only: an external image, or raw
  HTML with an external `src`, `<link href>`, CSS `url()` or `@import`, or `<script type="module">`, fails the build.
- Relative images must point at a copied file.
- Each error carries the source file and the 1-based line of the link.

## API reference

DocsBuilder has a `ProjectReference` to `src/MimVnaRetrieval/MimVnaRetrieval.csproj`, so `dotnet run --project tools/DocsBuilder`
builds the service first and the SDK copies `MimVnaRetrieval.xml` (the service's `GenerateDocumentationFile` output, a
"related file" of the referenced dll) next to `DocsBuilder.dll`. The reference must keep `ReferenceOutputAssembly` at its
default (true) or the xml is not copied.

The XML file is parsed on its own (no reflection). Members are grouped by `T:`/`M:`/`P:`/`F:`/`E:` doc ID under their
declaring type; a type whose ID starts with another type's ID is nested. Output goes to the **staff site only**:

- `api/index.html`: namespaces, each with its types and their one-line summaries.
- `api/<Type>.html`: one page per type. The file name is the type name without its namespace, dots kept for nested types,
  and a backtick arity becomes a dash: `SelectionEngine.html`, `WindowPlanner.PlannedRetrieval.html`, `Box-1.html` (for
  ``Box`1``, shown as `Box<T>`). Two types that would share a file name (compared ignoring case, or `index`) are a build error.
- Each type page has the summary, remarks, then Nested types, Constructors, Properties, Methods, Fields and Events. Every
  member has a readable signature built from its doc ID (`BeginSubmitAsync(long, CancellationToken)`; `System.Int64` and
  the other common BCL types become C# keywords; generic type parameters are `T`/`T1`.., method ones `TMethod`/`TMethod1`..),
  its summary, a `<param>` table, returns, remarks and `<exception>` rows. Members are sorted by name, then parameter count.
- Member anchors are `C_`, `P_`, `M_`, `F_`, `E_` plus the signature with other characters turned into `_`
  (`M_Reset_bool`); a clash on one page gets `_2`, `_3`.
- `<see cref>` becomes a link to the type page (plus `#member` anchor for a member) when the target is in the reference,
  otherwise `<code>ShortName</code>`. `<paramref>`, `<c>`, `<code>`, `<para>`, `<list>`, `<see langword>` are rendered; all text
  is HTML-escaped and unknown elements are reduced to their text.
- The pages use the normal layout. The staff sidebar gets an **API reference** entry (section "Reference", after all other
  sections) linking `api/index.html`. The user site has no `api/` folder and no entry.
- After rendering, the build checks that member ids are unique per page and that every internal link and anchor on the api
  pages resolves; a failure is a build error.

Linking from a staff Markdown page: write the link as `api/Name.html` or `../api/Name.html` (any leading `./` and `../`
are ignored), optionally with `#M_...`. It is rewritten to the right relative URL and the page and anchor must exist
(`API page 'api/X.html' not found in the API reference`). The same link on a page that is also in the user site fails the
usual way (`link to docs/api/X.html is not in the user site`). Manifest pages and copies may not use outputs under `api/`
on the staff site when the API reference is built (reserved).

From the library, `BuildOptions.XmlDocPath` turns the API reference on (null = no api pages and no sidebar entry);
`BuildResult.ApiPages` is the number of pages written. The tests pass `--xml` explicitly with `tests/DocsBuilder.Tests/Fixtures/api-fixture.xml`.
