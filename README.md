# MIM VNA Retrieval Service

A Windows service that reads **job files** (`.mimjob`) dropped into a shared Inbox and asks MIM to retrieve imaging
from the hospital VNA around reference dates. The images land in a MIM patient list that the job names. Only MIM's own
DICOM connection ever talks to the VNA: the service talks to the **MIM Assistant web API** over HTTPS and keeps its
state and audit trail in SQL Server.

The documentation is Markdown in `docs/guide/`, built into two offline HTML sites by `tools/DocsBuilder`. This file
is the hub of the staff site: it links to every page of it and holds no instructions of its own. Each fact lives in
one page, listed below.

## Where to start

| You are | Start with |
|---|---|
| A submitter writing a job file | [Overview](docs/guide/index.md), then [Writing a job file](docs/guide/submitter-guide.md) |
| An operator installing or running the service | [Operator guide](docs/guide/operator-guide.md) |
| A maintainer changing the code | [Architecture](docs/guide/architecture.md), then [Development](docs/guide/development.md) |
| A reviewer (IRB, compliance, MIM administrator) | [Security and PHI](docs/guide/security.md) |
| Running the pilot checks | [Pilot run sheet](docs/pilot/2026-12-04-pilot-run-sheet.md) |

The staff site (every page below, plus the API reference of the code) is installed in the `docs` folder next to the
program. Submitters get only the user pages, from the `Docs` folder on the share they already use. How to build and
deploy both is in [Development](docs/guide/development.md#build-the-documentation).

## Pages for submitters

These six pages are in both sites.

| Page | What it covers |
|---|---|
| [Overview](docs/guide/index.md) | What the service does for a submitter, where the folders are, privacy. |
| [Writing a job file](docs/guide/submitter-guide.md) | Every directive and column, validation, and how to submit. |
| [Worked examples](docs/guide/examples.md) | Three complete job files to copy, with downloads. |
| [Reading the results](docs/guide/results.md) | Every column of both result files, and every status and reason code. |
| [FAQ and common errors](docs/guide/faq.md) | Each rejection message and its fix, review reasons, timings. |
| [How it works](docs/guide/how-it-works.md) | The plain-language path from file to result, and how studies are chosen. |

## Pages for staff

These six pages and everything after them are in the staff site only.

| Page | What it covers |
|---|---|
| [Operator guide](docs/guide/operator-guide.md) | Install, upgrade, every setting, token rotation, status and cancel, troubleshooting. |
| [The process in detail](docs/guide/process.md) | Intake to close-out, with the state diagrams, reconciliation and retries. |
| [Architecture](docs/guide/architecture.md) | Components, the database schema, the MIM API calls, options validation. |
| [Known limitations](docs/guide/known-limitations.md) | MIM behaviour found in testing, and the items still to verify in the pilot. |
| [Security and PHI](docs/guide/security.md) | PHI flow, folder permissions, token storage, every audit event, accepted risks. |
| [Development](docs/guide/development.md) | Build, test, documentation rules, release steps and the release checklist. |

## Vendor specification and API reference

- [MIM Assistant API (vendor specification)](docs/api/README.md): the vendor's description of MIM's API, which the
  service calls. It is not an API offered by this service.
- The API reference of the service's own code (every public and internal type and member) is generated into the staff
  site from the XML comments; it has no Markdown source.

## Reviews, triage and pilot records

These documents are rendered into the staff site as a record of how the service got to its current state.

- [Repository review, 2026-12-03](docs/review/2026-12-03-repo-review.md), with the owner's decisions.
- [Code review, 2026-12-03](docs/review/2026-12-03-code-review.md) and its process evaluation.
- [Triage notes](docs/triage/README.md) for the top five findings:
  [R1](docs/triage/r1-transfer-cas.md),
  [R2](docs/triage/r2-guard-connection-leak.md),
  [R3](docs/triage/r3-original-jobfile-exposure.md),
  [R4](docs/triage/r4-deploy-script.md) and
  [R5](docs/triage/r5-intake-date-crash.md), and [issue #1](docs/triage/copy-count-false-failure.md) (a copy marked
  failed when MIM listed fewer series).
- [Pilot run sheet, 2026-12-04](docs/pilot/2026-12-04-pilot-run-sheet.md): the checks still open before production use.

## About this file

This page is the repository README, and it is also the [Documentation hub](README.md) page of the staff site.
Keep it short: it must stay at most 120 lines, link every staff page, repeat no heading of a guide, and contain no code
blocks. Commands belong in [Development](docs/guide/development.md) and the [Operator guide](docs/guide/operator-guide.md).
The rules for all documentation are in [Development](docs/guide/development.md#documentation-rules).
