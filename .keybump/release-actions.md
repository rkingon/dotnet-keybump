---
bump: minor
---

## KeyBump
- **GitHub Actions for releasing in CI:** `actions/plan`, `actions/release-pr` and `actions/publish`, used as
  `rkingon/dotnet-keybump/actions/<name>@v<version>`. Each installs the KeyBump of its own version, outside the
  checkout. A repository's `publish.yml` becomes a few lines of its own (checkout, the NuGet login, its `pack`
  command), and fixes to the release logic arrive with the action's version.

## Docs
- **[Releasing in CI](README.md#releasing-in-ci):** the workflow on the actions, and each action's inputs.
