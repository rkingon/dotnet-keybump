---
bump: minor
---

## KeyBump
- **`keybump init [--force] [--no-tool]`:** sets a repository up: KeyBump pinned in its tool manifest, `.keybump/`
  with a config of the defaults and a README, and the check and publish workflows on the actions, pinned to this
  KeyBump's version. Files already there are kept unless forced. It ends with what still needs a person: the
  changelog's newest release and its tag, an `Unreleased` section, the packages it found, and the GitHub and
  nuget.org settings.

## Docs
- **[Install](README.md#install):** `dnx KeyBump init`.
