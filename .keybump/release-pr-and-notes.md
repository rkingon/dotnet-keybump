---
bump: minor
---

## KeyBump
- **Below 1.0, a `major` bump moves the version like a `minor`** (`initialDevelopment`, on by default), so 1.0.0 comes
  only when it's named. Change files keep their `major`, and it still leads its section.
- **`"pre"` in config:** the prerelease line a worked-out version stays on, without `--pre`; going final is deleting it
  on main.
- **`release --summary-from <ref>`:** a rebuilt release keeps the opening paragraph written on that branch, and falls
  back to a draft.
- **`keybump notes <version> [--link-base <url>]`:** a release's entry, from the archive too, its relative links made
  absolute (`{version}` filled in) for a GitHub release or a pull request; `latest --notes` takes `--link-base` too.

## Docs
- **[Releasing in CI](README.md#releasing-in-ci):** each release published from its own commit, the release pull
  request kept across rebuilds, and its checks started by a personal or App token.
