# Notes for coding agents

Build, test and documentation rules are in [Development](docs/guide/development.md). This file holds only what an
agent needs to land a change.

## Landing

- **No CI.** The repository has no GitHub Actions workflows, so a PR shows no checks, and that is expected for every
  PR. Before merging, run the test commands from [Development](docs/guide/development.md#test) locally on the PR's
  head (the SQL-backed tests need LocalDB), and record the pass counts in the PR description.
- **Merge.** Squash-merge into `main` and delete the branch.
- **Owner review.** Changes to parsing, study selection or matching code under `src/` need the owner's review before
  they are merged.
