# Changelog

## 0.2.0 (2026-12-06)

Releases through a pull request in CI: a push to main drafts the next release, a person writes what it is, and merging it publishes. Also `latest` for tags and release notes, link checks, `stamp` and `archive`.

### KeyBump
- **`check --base`** counts a change file that was edited or deleted, not only one added: a follow-up to an
  unreleased change edits it, and a revert deletes its own.
- **`check`** fails a relative link in a change that leads nowhere from the changelog, and a changelog with an
  unwritten draft.
- **`keybump latest [--notes]`:** the newest release's version, or its entry, for a tag or a GitHub release.
- **`release --draft`:** the opening paragraph left as `TODO(keybump): what this release is.` for a person to write;
  `check` fails, and no release runs, until they do.
- **Within a section**, the largest bumps come first, and a list item several changes wrote word for word appears once.
- **`stamp`:** text written before its version was known (`release: next`) replaced with the version at release, in
  the files the rule names.
- **`archive`:** releases past the newest `keep` move to `<directory>/<version>.md`, their relative links rewritten to
  still lead where they did; an archive file is never overwritten.
- **A draft is a paragraph that's only the draft line:** notes that quote it, in code or in prose, no longer read as an
  unwritten draft.

### Docs
- **[README](README.md):** how it works end to end, the commands and exit codes, releasing in CI through a release pull
  request, and stamp and archive.

## 0.1.0 (2026-12-05)

The first release: each change adds a file under `.keybump/` with its bump, `check` holds them in CI, and `release` works out the version and merges them into `CHANGELOG.md`.

### KeyBump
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

### Docs
- **[README](README.md):** a change's shape, the commands, `.keybump/config.json`, the CI workflow and moving a changelog
  onto KeyBump.
