# KeyBump

Changesets for .NET repositories whose packages ship in lockstep. Each change adds a small markdown file under
`.keybump/` with its bump. A release works out the version, merges the changes into `CHANGELOG.md`, and deletes them.
Branches never edit the changelog itself, so they can't conflict there.

KeyBump never writes a version into a project file and never tags or publishes. The tag carries the version KeyBump
printed, and your `publish.yml` packs and pushes it.

```shell
dotnet new tool-manifest            # once per repository
dotnet tool install --local KeyBump --prerelease

dotnet keybump add --bump minor      # .keybump/<branch>.md, to write
dotnet keybump check                 # every change well-formed
dotnet keybump release --summary-file notes.md
```

## A change

A change is its bump, then `## <Section>` headings, each followed by what changed, written as it should read in the
changelog:

```md
---
bump: major
---

## Upgrading
- **`AcmeOptions.Timeout` is gone:** set `AcmeOptions.SendTimeout`.

## Acme.Http
- **`RetryBudget.PerCaller`:** a caller's retries capped per window ([guide](docs/retries.md#budgets)).

## Docs
- **[Retries](docs/retries.md):** budgets, and what a spent one answers.
```

- `bump` is `major` (an app has to change), `minor` (something new) or `patch` (a fix). The release takes the largest.
- The sections are the configured ones (below): `Upgrading`, one per package, `Docs`, `Decisions` by default. A
  heading that isn't one fails `check`, naming the one it meant (`acme.http` → `Acme.Http`).
- Write links relative to the changelog, not to `.keybump/`.
- No headings inside a section: rendered, a section is a `###`, and one inside it would read as a sibling package.
  Lead with bold (`**...:**`) instead.
- Block comments (`<!-- -->` on lines of their own) are dropped. Code fences are copied as written, and nothing in one
  is read as a heading.

## A release

```shell
dotnet keybump release --summary-file notes.md            # or --summary "..."
dotnet keybump release --dry-run                          # print the version and the release, change nothing
dotnet keybump release --pre alpha --summary-file notes.md
dotnet keybump release 2.0.0-beta.1 --summary-file notes.md
```

With no version, the last release plus the largest bump, as npm's semver increments it:

| Last release | Largest bump | `--pre` | Next |
| --- | --- | --- | --- |
| `1.2.3` | `minor` | | `1.3.0` |
| `1.0.0-rc.1` | `minor` | | `1.0.0` (a prerelease already covers it) |
| `1.0.0-rc.1` | any | `rc` | `1.0.0-rc.2` |
| `2.0.0-alpha.3` | `patch` | `alpha` | `2.0.0-alpha.4` |
| `1.0.0` | `minor` | `beta` | `1.1.0-beta.1` |

A named version wins, and the bumps go unread. Changes then need none. The last release is the changelog's first
`##` heading that names a version.

KeyBump writes the release above the newest one:

```md
## 2.4.0 (2026-12-06)

<the summary: what the release is>

**Upgrading:**

- ...

### Acme
- ...

### Acme.Http
- ...

### Docs
- ...
```

Sections come in the configured order, packages in the solution's. Within a section, changes come in filename order.
Consecutive lists merge into one list. Only sections something was written under appear.

KeyBump releases nothing, and writes nothing, if any change is malformed, the version is already in the changelog (Keep
a Changelog's `## [1.0.0]` headings included), or the changelog still has an `Unreleased` section. A version is
SemVer 2.0 with no `v` and no build metadata.

## Packages

`@packages` in `sections` stands for every project in the root's `*.slnx` (or `*.sln`) whose evaluated `IsPackable` is
`true`, headed by its `PackageId`. MSBuild evaluates them all in one process, so `IsPackable` set in
`Directory.Build.props` and flipped per project reads as the build reads it. `dotnet keybump packages` prints the list.

## Configuration

`.keybump/config.json` is optional, and every key in it is too:

```json
{
  "changelog": "CHANGELOG.md",
  "solution": "Acme.slnx",
  "sections": ["Upgrading", "@packages", "Acme.Analyzers", "Docs", "Decisions"],
  "watch": ["src/**", "docs/**", "Directory.*.props"]
}
```

| Key | Default | |
| --- | --- | --- |
| `changelog` | `CHANGELOG.md` | The changelog, relative to the repository's root. |
| `solution` | the root's only solution | Required when the root has more than one. |
| `sections` | `["Upgrading", "@packages", "Docs", "Decisions"]` | Release order. Any name beyond `Upgrading` and `@packages` is a section of its own, such as a project that ships inside another package but has notes of its own. |
| `watch` | `["src/**"]` | Paths a pull request can't change without adding a change. `*` matches within a path segment and `**` across segments. |
| `packages` | discovered | A fixed list in place of discovery, for a repository MSBuild can't evaluate. |

An unknown key is an error.

## In CI

`check` validates every change. With `--base`, it also fails a pull request that changes a watched path since its
merge base without adding a `.keybump/*.md` (committed changes only). A release branch's pull request passes by adding a
new dated release to the changelog instead: its changes were added and consumed on the branch.

A workflow of its own keeps a label change from re-running your tests:

```yaml
# .github/workflows/keybump.yml
name: Changelog

on:
  pull_request:
    types: [opened, synchronize, reopened, labeled, unlabeled]

permissions:
  contents: read

jobs:
  keybump:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 0
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      - run: dotnet tool restore
      - run: dotnet keybump check
      - if: ${{ !contains(github.event.pull_request.labels.*.name, 'no-changelog') }}
        run: dotnet keybump check --base "origin/$BASE"
        env:
          BASE: ${{ github.base_ref }}
```

The `no-changelog` label waives the requirement for a change, never the validation. In a workflow that checks out the
pull request's merge commit with `fetch-depth: 2`, `--base HEAD^1` works too.

## Moving a changelog onto KeyBump

1. If the changelog has an `Unreleased` section, move its notes into a change (`dotnet keybump add`) and delete the
   heading. KeyBump refuses to release while one is there.
2. Add `.keybump/config.json` if the defaults don't fit: `sections` for your extra sections, `watch` for what has to come
   with a change.
3. Wherever your contributing notes or agent instructions say to edit `CHANGELOG.md`, point them at `dotnet keybump add`.
   Point your release steps at `dotnet keybump release`.

Releases already in the changelog stay as they are.
