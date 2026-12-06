---
bump: minor
---

## KeyBump
- **GitHub Actions for releasing in CI:** `actions/plan`, `actions/release-pr` and `actions/publish`, used as
  `rkingon/dotnet-keybump/actions/<name>@v<version>`. Each installs exactly the KeyBump of its own version, outside
  the checkout. A repository's `publish.yml` becomes a few lines of its own (checkout, the NuGet login, its `pack`
  command), and fixes to the release logic arrive with the action's version. The release pull request is drafted from
  the base's tip; publishing reads what's unpublished afresh, so a rerun resumes where the last stopped.
- **`keybump plan`:** `pending` and `releases` as GitHub output lines, for a workflow to decide on.

## Docs
- **[Releasing in CI](README.md#releasing-in-ci):** the workflow on the actions, and each action's inputs.
- **`keybump verify-packages <dir> --version <v>`:** every package's own version, read from its nuspec; publishing pushes
  nothing unless each is the release's.
- **`release --if-pending`:** no changes is no release, not a failure, for a workflow that drafts whenever one is due.
