---
bump: minor
---

## KeyBump
- **`keybump init [--force] [--no-tool] [--branch <name>]`:** sets a repository up: KeyBump pinned in its own tool
  manifest, `.keybump/` with a config of the defaults and a README, and the check and publish workflows on the
  actions at this KeyBump's version and its default branch. Their pack builds the solution each release's own tree
  names (`$SOLUTION`), and tests it as global.json's test runner takes a solution. Files already there are kept unless
  forced, and the pin comes first, so a failed one writes nothing. It ends with what `keybump check` and `keybump
  unpublished` say of the repository, and what needs a person.

## Docs
- **[Install](README.md#install):** `dotnet dnx KeyBump init`.
