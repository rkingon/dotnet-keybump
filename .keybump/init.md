---
bump: minor
---

## KeyBump
- **`keybump init [--force] [--no-tool]`:** sets a repository up: KeyBump pinned in its own tool manifest, `.keybump/`
  with a config of the defaults and a README, and the check and publish workflows on the actions, pinned to this
  KeyBump's version. Files already there are kept unless forced, and the pin comes first, so a failed one writes
  nothing. It ends with what still needs a person: the changelog's newest release and whether it's tagged, an
  `Unreleased` section, the packages it found, and the GitHub and nuget.org settings.

## Docs
- **[Install](README.md#install):** `dotnet dnx KeyBump init`.
