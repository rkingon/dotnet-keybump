---
bump: minor
---

## KeyBump
- **GitHub Actions for releasing in CI:** `actions/plan`, `actions/release-pr` and `actions/publish`, used as
  `rkingon/dotnet-keybump/actions/<name>@v<version>`. Each installs exactly the KeyBump its tag names, outside the
  checkout, and runs one command of it. The workflow `init` writes is checkout, setup, the actions and your `pack`.
- **`keybump release-pr --base <branch>`:** drafts the release from the base's tip, keeps the opening paragraph written
  on the release branch, pushes only over the branch it read, and opens, updates or (when its changes were withdrawn)
  closes the pull request.
- **`keybump publish --pack <shell>`:** each untagged release from its own commit, oldest first: that tree's check, the
  pack, every package and symbol package verified against what the commit ships, the push, then the tag and GitHub
  release (marked a prerelease for a prerelease version). A rerun resumes where the last stopped.
- **`keybump plan`:** `pending` and `releases` as GitHub output lines, for a workflow to decide on.
