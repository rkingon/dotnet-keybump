---
bump: minor
---

## KeyBump
- **`keybump add [slug] [--bump <bump>]`:** writes `.keybump/<slug>.md` for a change, named for the branch, its
  sections listed in a comment.
- **`keybump check [--base <ref>]`:** every change held to the configured sections (a near miss named), fences and
  comments read as markdown; with `--base`, a watched path changed since the merge base needs a change added, or a
  new dated release.
- **`keybump release [<version> | --pre <id>] --summary-file <path>`:** every change merged into `CHANGELOG.md` above
  the newest release, in section order then filename order, and deleted. With no version, the last release plus the
  largest bump. Nothing written if any change is malformed, the version is there already, or an `Unreleased` section
  is left.
- **`keybump packages`:** the solution's packable projects by `PackageId`, in solution order, from one MSBuild evaluation.

## Docs
- **[README](README.md):** a change's shape, the commands, `.keybump/config.json`, the CI workflow and moving a changelog
  onto KeyBump.
