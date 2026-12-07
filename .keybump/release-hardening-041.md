---
bump: patch
---

## KeyBump
- **Credentials stay with what needs them:** `publish` takes the NuGet key, the GitHub token and the job's OIDC request
  token out of the environment of everything it starts (MSBuild, git, the pack); only the push and `gh` get them.
- **The pack is told each release's test runner:** `$TEST_RUNNER` (`Microsoft.Testing.Platform` or `VSTest`, from that
  release's global.json), and the workflow `init` writes runs `dotnet test` the way it takes a solution. A runner
  switched between releases no longer breaks publishing an older one.
- **The release pull request is never chosen from a stale read:** an open pull request that describes another commit
  than the branch's tip is read again before anything is pushed, opened or updated; GitHub's lists are read to their
  last page.
- **Solutions as they're named:** config's `solution` names a file from the repository's root with `/` and no `.` or
  `..`; spaces and quotes are fine. A link anywhere on its path stops the release, a package list included.
- **Packages by their identity:** legacy symbols packages are told apart by the package's own id and version (with or
  without the version in the name, in any case), so a prerelease ending in `.symbols` publishes.
- **Odd names read as written:** a configuration with a comma, a repository folder ending in a space, a `null`
  global.json or a lowercase test runner.
- **`init`** sets up the SDK from global.json only when it pins one, and passes the release's token to `publish`.

## Docs
- **[What it doesn't do](README.md#what-it-doesnt-do):** a release made by hand on its own branch (leave `release-pr`
  out), action refs are tags, the NuGet key's hour, credentials, and Windows.
