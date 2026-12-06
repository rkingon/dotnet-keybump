# KeyBump

Changesets for .NET repositories whose packages ship in lockstep. Each pull request adds a small markdown file under
`.keybump/` saying what changed and how big a change it is. A release works out the next version from those bumps,
merges the files into `CHANGELOG.md`, and deletes them. Branches never edit the changelog itself, so they never
conflict there.

KeyBump never writes a version into a project file, and it never publishes. The version lives in the changelog and the
tag; your publish workflow packs with `-p:Version` and pushes.

## How it works

1. **A change.** A pull request adds `.keybump/<name>.md` (`dotnet keybump add --bump minor`) with its bump and what
   changed, in the changelog's words.
2. **CI holds it.** `dotnet keybump check --base origin/main` fails a pull request that touches `src/` without one, and
   any change that's malformed or links to nothing.
3. **A release.** `dotnet keybump release` works out the version (the last release plus the largest bump), writes it
   into `CHANGELOG.md` and deletes the changes. Run it yourself, or let a workflow open a release pull request for it
   ([below](#releasing-in-ci)).
4. **Publishing.** Once the release is on main, your workflow tags `v$(dotnet keybump latest)`, packs with that
   version and pushes.

## Install

Requires the .NET 10 SDK and git.

```shell
dotnet new tool-manifest           # once per repository
dotnet tool install --local KeyBump
```

Then `dotnet keybump <command>`. Every command runs from the repository's root, wherever you are in it.

## A change

Its bump, then a `## <Section>` for each section it touches, with what changed written as it should read in the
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

- **`bump`** is `major` (users have to change something), `minor` (something new) or `patch` (a fix). It's optional
  only if you always name the version yourself.
- **Sections** are the configured ones: `Upgrading`, one per package, `Docs` and `Decisions` by default. A heading
  that isn't one fails `check`, which suggests the one you probably meant (`acme.http` → `Acme.Http`).
- **Links** are written relative to the changelog, not to `.keybump/`, and `check` fails one whose file doesn't exist.
  Anchors and external URLs aren't checked.
- **No headings inside a section.** Once rendered, a section is a `###`, and a heading inside it would read as another
  package. Lead with bold (`**...:**`) instead.
- **Comments** (`<!-- -->` on lines of their own) are dropped. Code fences are copied as written, and nothing inside
  one counts as structure.

## Commands

| Command | |
| --- | --- |
| `add [slug] [--bump major\|minor\|patch]` | Writes `.keybump/<slug>.md` with the sections listed in a comment. The slug defaults to the branch name, the bump to `patch`. |
| `check [--base <ref>]` | Validates every change and the changelog. With `--base`, a watched path changed since the merge base also needs a change added, edited or deleted, or a new dated release. |
| `release [<version> \| --pre <id>] (--summary <text> \| --summary-file <path> \| --draft) [--date yyyy-MM-dd] [--dry-run]` | Merges every change into the changelog and deletes them. |
| `latest [--notes]` | Prints the newest release's version, or with `--notes` its entry, for a tag or a GitHub release. |
| `packages` | Prints the packages in the order their sections render. |

Exit codes: `0` for success, `1` when a check fails (every problem is listed), `2` for input KeyBump can't use (the
message says why).

## Releasing

```shell
dotnet keybump release --summary-file notes.md             # or --summary "..."
dotnet keybump release --dry-run                           # print the version and the entry, change nothing
dotnet keybump release --pre rc --summary-file notes.md
dotnet keybump release 2.0.0-beta.1 --summary-file notes.md
```

With no version given, KeyBump takes the last release (the changelog's first `##` heading that names a version) and
applies the largest bump, the way npm's semver increments:

| Last release | Largest bump | `--pre` | Next |
| --- | --- | --- | --- |
| `1.2.3` | `minor` | | `1.3.0` |
| `1.0.0-rc.1` | `minor` | | `1.0.0` (a prerelease already covers it) |
| `1.0.0-rc.1` | any | `rc` | `1.0.0-rc.2` |
| `2.0.0-alpha.3` | `patch` | `alpha` | `2.0.0-alpha.4` |
| `1.0.0` | `minor` | `beta` | `1.1.0-beta.1` |

A version you name wins, and the bumps aren't read. The first release has to be named, because there's nothing to
bump from.

The release goes above the newest one:

```md
## 1.3.0 (2026-12-06)

<the summary: what the release is>

**Upgrading:**

- ...

### Acme
- ...

### Docs
- ...
```

- **Sections** come in the configured order, packages in the solution's order. Within a section, the largest bumps
  come first, then filename order. Consecutive lists merge into one, and a list item that several changes wrote word
  for word appears once.
- **`--draft`** writes `TODO(keybump): what this release is.` as the opening paragraph. `check` fails, and no further
  release runs, until someone writes the real one.
- **Nothing is released**, and nothing is written, if any change is malformed, the version is already there (archived,
  or in Keep a Changelog's `## [1.0.0]` form, included), a draft is unwritten, or the changelog still has an
  `Unreleased` section. A version is SemVer 2.0 with no `v` and no build metadata.

## Packages

`@packages` in `sections` stands for every project in the root's `*.slnx` (or `*.sln`) whose evaluated `IsPackable` is
`true`, under its `PackageId`. MSBuild evaluates them all in one process, so an `IsPackable` set in
`Directory.Build.props` and overridden per project is read the way the build reads it. `dotnet keybump packages`
prints the list.

## Configuration

`.keybump/config.json` is optional, and so is every key in it:

```json
{
  "changelog": "CHANGELOG.md",
  "solution": "Acme.slnx",
  "sections": ["Upgrading", "@packages", "Acme.Analyzers", "Docs", "Decisions"],
  "watch": ["src/**", "docs/**", "Directory.*.props"],
  "stamp": [{ "files": ["docs/decisions/*.md"], "replace": "release: next", "with": "release: {version}" }],
  "archive": { "keep": 2, "directory": "docs/changelog" }
}
```

| Key | Default | |
| --- | --- | --- |
| `changelog` | `CHANGELOG.md` | Relative to the repository's root. |
| `solution` | the root's only solution | Required when the root has more than one. |
| `sections` | `["Upgrading", "@packages", "Docs", "Decisions"]` | Release order. Any name besides `Upgrading` and `@packages` is a section of its own, for example a project that ships inside another package but has its own notes. |
| `watch` | `["src/**"]` | Paths a pull request can't change without a change file. `*` matches within one path segment, `**` across segments. |
| `stamp` | none | Text written before its version was known, such as `release: next` in a decision record. The release replaces it in the matching files that git tracks, or would. |
| `archive` | none | Keeps the newest `keep` releases in the changelog and moves each older one to `<directory>/<version>.md`, rewriting its relative links so they still work from there. It never overwrites a file. |
| `packages` | discovered | A fixed list instead of discovery, for a repository MSBuild can't evaluate. |

An unknown key is an error.

## Checking pull requests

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

- **The `no-changelog` label** lifts the requirement for a change file, never the validation.
- **A follow-up pull request** that edits an unreleased change, or a revert that deletes one, counts as describing
  itself.
- **A release branch's pull request** counts if it adds a new dated release: its changes were added and consumed on
  the branch.
- **Only committed changes count.**

## Releasing in CI

Like changesets' version pull request: every push to main with pending changes opens (or rebuilds) a **Release x.y.z**
pull request holding the drafted release. You write its opening paragraph and merge it. The next run on main sees an
untagged release, publishes it, then tags it and creates a GitHub release.

```yaml
# .github/workflows/publish.yml
name: Publish

on:
  push:
    branches: [main]

permissions:
  contents: read

concurrency:
  group: publish
  cancel-in-progress: false

jobs:
  plan:
    runs-on: ubuntu-latest
    outputs:
      pending: ${{ steps.plan.outputs.pending }}
      unpublished: ${{ steps.plan.outputs.unpublished }}
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 0
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      - run: dotnet tool restore
      - id: plan
        run: |
          if find .keybump -maxdepth 1 -name '*.md' ! -iname 'readme.md' | grep -q .; then
            echo pending=true >> "$GITHUB_OUTPUT"
          fi
          version=$(dotnet keybump latest)
          if ! git rev-parse -q --verify "refs/tags/v$version" > /dev/null; then
            echo "unpublished=$version" >> "$GITHUB_OUTPUT"
          fi

  release-pr:
    needs: plan
    if: needs.plan.outputs.pending == 'true'
    runs-on: ubuntu-latest
    permissions:
      contents: write
      pull-requests: write
    env:
      GH_TOKEN: ${{ github.token }}
    steps:
      - uses: actions/checkout@v7
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      - run: dotnet tool restore
      - run: dotnet keybump release --draft
      - run: |
          version=$(dotnet keybump latest)
          git config user.name "github-actions[bot]"
          git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
          git checkout -B keybump/release
          git add -A
          git commit -q -m "Release $version"
          git push -f origin keybump/release
          if gh pr view keybump/release --json state -q .state 2> /dev/null | grep -q OPEN; then
            gh pr edit keybump/release --title "Release $version" --body "$(dotnet keybump latest --notes)"
          else
            gh pr create --base main --head keybump/release --title "Release $version" --body "$(dotnet keybump latest --notes)"
          fi

  publish:
    needs: plan
    if: needs.plan.outputs.unpublished != ''
    runs-on: ubuntu-latest
    permissions:
      contents: write
    env:
      VERSION: ${{ needs.plan.outputs.unpublished }}
      GH_TOKEN: ${{ github.token }}
    steps:
      - uses: actions/checkout@v7
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      - run: dotnet tool restore
      - run: dotnet keybump check        # stops a release merged with its draft unwritten
      - run: dotnet pack -c Release -p:Version=$VERSION -o artifacts
      - run: dotnet nuget push "artifacts/*.nupkg" --source https://api.nuget.org/v3/index.json --skip-duplicate --api-key ...
      - run: gh release create "v$VERSION" --target "$GITHUB_SHA" --title "v$VERSION" --notes "$(dotnet keybump latest --notes)"
```

- **Allow Actions to open pull requests:** turn on *Settings → Actions → General → Allow GitHub Actions to create and
  approve pull requests*.
- **The release pull request runs no checks**, because GitHub doesn't start workflows for pull requests a workflow
  opens.
- **A push to main rebuilds the release pull request** from scratch, so write its opening paragraph last.
- **Tagging comes last**, so a push to nuget.org that fails is retried by the next run (`--skip-duplicate`). The tag
  is what marks a release as published.
- **For Trusted Publishing**, add `environment` and `id-token: write` to the publish job and log in with
  `NuGet/login`.

## Moving a changelog onto KeyBump

1. Name your newest release the way KeyBump reads it: a `## <version>` heading, which may be bracketed. `latest`
   and the bumps start from it.
2. If the changelog has an `Unreleased` section, move its notes into a change (`dotnet keybump add`) and delete the
   heading.
3. Add `.keybump/config.json` if the defaults don't fit.
4. Wherever your contributing notes or agent instructions say to edit `CHANGELOG.md`, point them at
   `dotnet keybump add`. Point your release steps at `dotnet keybump release`, or at the workflow above.

Releases already in the changelog stay as they are.
