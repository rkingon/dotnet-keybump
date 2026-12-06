---
bump: minor
---

## KeyBump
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

## Docs
- **[README](README.md):** how it works end to end, the commands and exit codes, releasing in CI through a release pull
  request, and stamp and archive.
