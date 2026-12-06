---
bump: minor
---

## KeyBump
- **GitHub Actions for releasing in CI:** `actions/plan`, `actions/release-pr` and `actions/publish`, used as
  `rkingon/dotnet-keybump/actions/<name>@v<version>`. Each installs exactly the KeyBump its tag names, outside the
  checkout, and runs one command of it. The workflow `init` writes is checkout, setup, the actions and your `pack`.
- **`keybump release-pr`** (GitHub Actions only, on every push, whatever plan decided): in a worktree of the base's
  fetched tip, drafts the release, keeps the opening paragraph written on the release branch, pushes only over the
  branch it read, and opens or updates the pull request; when the changes were withdrawn, closes it and deletes its
  branch. It only touches the base's own release branch: a release pull request into the base comes from it, its tip
  is KeyBump's release commit for that base, or a release pull request was merged from exactly that tip.
- **`keybump publish`** (GitHub Actions only): decides from the base's fetched tip and origin's tags, then publishes
  each untagged release in a worktree of its own commit, oldest first: that tree's check, what it ships settled before
  the pack runs (packable in the pack's configuration and version, multi-target projects included, or config's list),
  the pack (told the release's solution as `$SOLUTION`), exactly those packages verified with their `.snupkg` symbols,
  each pushed on its own, then the tag and GitHub release (a prerelease for a prerelease version). A rerun resumes
  where the last stopped. See the README for what it doesn't do.
- **`keybump plan [--base <branch>]`:** `pending` and `releases` as GitHub output lines, decided from the branch's
  fetched tip, for a workflow to decide on.
