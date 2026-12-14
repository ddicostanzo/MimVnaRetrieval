# Notes for coding agents

Build, test and documentation rules are in [Development](docs/guide/development.md). This file holds only what an
agent needs to land a change.

## Landing

- **Tracker.** Issues and pull requests live in this repository on GitHub. File new work as an issue there.
- **CI.** The `CI` workflow (`.github/workflows/ci.yml`) runs the test commands from
  [Development](docs/guide/development.md#test) on a Windows runner for every PR and every push to `main`. Its
  `Build and test` check is a required status on `main`, for administrators too: GitHub blocks a merge until the check
  is green on the PR's head, and rejects a direct push to `main`.
- **Local run.** Before merging, also run the test commands locally on the PR's head (the SQL-backed tests need
  LocalDB), and record the pass counts in the PR description.
- **Merge.** Squash-merge into `main` and delete the branch.
- **Owner review.** Changes to parsing, study selection or matching code under `src/` need the owner's review before
  they are merged.
