# Notes for coding agents

Build, test and documentation rules are in [Development](docs/guide/development.md). This file holds only what an
agent needs to land a change.

## Landing

- **Tracker.** Issues and pull requests live in this repository on GitHub. File new work as an issue there.
- **CI.** The `CI` workflow (`.github/workflows/ci.yml`) runs the test commands from
  [Development](docs/guide/development.md#test) on a Windows runner for every PR and every push to `main`. Merge only
  when its check is green. GitHub does not enforce this: the check is not a required status.
- **Local run.** Before merging, also run the test commands locally on the PR's head (the SQL-backed tests need
  LocalDB), and record the pass counts in the PR description.
- **Merge.** Squash-merge into `main` and delete the branch.
- **Owner review.** Changes to parsing, study selection or matching code under `src/` need the owner's review before
  they are merged.
