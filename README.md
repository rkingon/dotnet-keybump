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
| `release [<version> \| --pre <id>] (--summary <text> \| --summary-file <path> \| --summary-from <ref> \| --draft) [--date yyyy-MM-dd] [--dry-run]` | Merges every change into the changelog and deletes them. `--summary-from` keeps the opening paragraph written on another branch's draft of the same release, and falls back to a draft. |
| `latest [--notes [--link-base <url>] \| --commit]` | Prints the newest release's version, its entry, or the commit where it was complete on main. |
| `notes <version> [--link-base <url>]` | Prints a release's entry, from the archive too. `--link-base` makes its relative links absolute, with `{version}` filled in: `https://github.com/owner/repo/blob/v{version}/`. |
| `unpublished [--json]` | Prints each release after the newest one tagged `v<version>`, oldest first, with the commit to publish it from. |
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

- **Below 1.0**, SemVer's initial development, a `major` bump moves the version like a `minor` (`0.2.0` → `0.3.0`), so
  1.0.0 comes only when you name it. Change files keep their `major`, and it still leads its section. Set
  `"initialDevelopment": false` to let `major` reach 1.0.0.
- **`"pre": "rc"`** in config holds a prerelease line without `--pre` on every release. Going final means deleting that
  line on main: the release pull request that rebuilds next works out the final version. A release already drafted
  keeps its prerelease heading until then.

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
| `initialDevelopment` | `true` | Below 1.0, a `major` bump moves the version like a `minor`. |
| `pre` | none | A prerelease line every worked-out version stays on, as `--pre` does. A named version ignores it. |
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

Like changesets' version pull request: every push to main with pending changes opens or rebuilds a **Release x.y.z**
pull request holding the drafted release. You write its opening paragraph and merge it. The next run on main finds
every release not yet tagged, publishes each one from the commit that made it, oldest first, then tags it and creates
a GitHub release.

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
      releases: ${{ steps.plan.outputs.releases }}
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
          releases=$(dotnet keybump unpublished --json)   # its own line, so a failure fails the step
          echo "releases=$releases" >> "$GITHUB_OUTPUT"

  release-pr:
    needs: plan
    if: needs.plan.outputs.pending == 'true'
    runs-on: ubuntu-latest
    permissions:
      contents: write
      pull-requests: write
    env:
      GH_TOKEN: ${{ secrets.KEYBUMP_TOKEN || github.token }}
      BRANCH: keybump/release
    steps:
      - uses: actions/checkout@v7
        with:
          token: ${{ secrets.KEYBUMP_TOKEN || github.token }}
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      - run: dotnet tool restore
      - name: Rebuild the release pull request
        run: |
          git config user.name "github-actions[bot]"
          git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
          for attempt in 1 2 3; do
            git checkout -q --detach "$GITHUB_SHA"
            git reset -q --hard && git clean -qfd
            status=0
            git ls-remote --exit-code --heads origin "$BRANCH" > /dev/null || status=$?
            if [ "$status" -eq 0 ]; then
              git fetch -q origin "+refs/heads/$BRANCH:refs/keybump/previous"
              lease="refs/heads/$BRANCH:$(git rev-parse refs/keybump/previous)"
              summary=(--summary-from refs/keybump/previous)
            elif [ "$status" -eq 2 ]; then
              lease="refs/heads/$BRANCH:"
              summary=(--draft)
            else
              exit "$status"
            fi
            dotnet keybump release "${summary[@]}"
            version=$(dotnet keybump latest)
            git add -A
            git commit -q -m "Release $version"
            if git push -q --force-with-lease="$lease" origin "HEAD:refs/heads/$BRANCH"; then
              echo "VERSION=$version" >> "$GITHUB_ENV"
              exit 0
            fi
          done
          exit 1
      - run: |
          notes=$(dotnet keybump notes "$VERSION" --link-base "https://github.com/$GITHUB_REPOSITORY/blob/$(git rev-parse HEAD)/")
          if gh pr view "$BRANCH" --json state -q .state 2> /dev/null | grep -q OPEN; then
            gh pr edit "$BRANCH" --title "Release $VERSION" --body "$notes"
          else
            gh pr create --base main --head "$BRANCH" --title "Release $VERSION" --body "$notes"
          fi

  publish:
    needs: plan
    if: needs.plan.outputs.releases != '[]' && needs.plan.outputs.releases != ''
    runs-on: ubuntu-latest
    permissions:
      contents: write
    env:
      GH_TOKEN: ${{ github.token }}
      RELEASES: ${{ needs.plan.outputs.releases }}
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 0
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      # Main's KeyBump, outside the checkout, so every release's tree is read by the same one.
      - run: |
          dotnet tool restore
          version=$(dotnet tool list --local | awk '$1 == "keybump" { print $2 }')
          dotnet tool install KeyBump --version "$version" --tool-path "$RUNNER_TEMP/keybump"
          echo "$RUNNER_TEMP/keybump" >> "$GITHUB_PATH"
      - run: |
          for release in $(jq -c '.[]' <<< "$RELEASES"); do
            version=$(jq -r .version <<< "$release")
            commit=$(jq -r .commit <<< "$release")
            git checkout -q --force "$commit"
            git clean -qxdf
            keybump check
            keybump notes "$version" --link-base "https://github.com/$GITHUB_REPOSITORY/blob/v{version}/" > "$RUNNER_TEMP/notes.md"
            test -s "$RUNNER_TEMP/notes.md"
            dotnet pack -c Release -p:Version="$version" -o "$RUNNER_TEMP/artifacts/$version"
            dotnet nuget push "$RUNNER_TEMP/artifacts/$version/*.nupkg" --source https://api.nuget.org/v3/index.json --skip-duplicate --api-key ...
            gh release create "v$version" --target "$commit" --title "v$version" --notes-file "$RUNNER_TEMP/notes.md"
          done
```

- **Each release ships from its own commit**: the first commit on main (following first parents) where its entry is
  in the changelog and isn't a draft. A merge commit, a squash or a rebase all resolve to where the release became
  whole, and nothing merged later changes it. A release that was removed and put back counts from when it came back.
  Archived releases keep their place, and a renamed changelog is followed when git detects the rename (it compares
  content, so rename it in a commit of its own).
- **Releases are published in order** and stop at the first failure, so no tag gets ahead of a release that didn't
  ship. Tagging comes last: a push to nuget.org that fails is retried by the next run (`--skip-duplicate`).
- **Before the first `v<version>` tag**, only the newest release counts, so untagged history from before KeyBump is
  never published.
- **`unpublished` fails** rather than guess: when the clone is shallow (use `fetch-depth: 0`), when the newest release
  was merged as a draft, or when a release's own commit can't be told (it first appeared alongside another, or straight
  in the archive). Tag that one by hand: `git tag v<version> <commit>`.
- **The release pull request keeps your summary.** A push to main rebuilds it from main and keeps the opening
  paragraph you wrote. It only pushes over the branch it read from, so an edit made in the meantime is never lost.
- **Allow Actions to open pull requests:** turn on *Settings → Actions → General → Allow GitHub Actions to create and
  approve pull requests*.
- **For Trusted Publishing**, add `environment` and `id-token: write` to the publish job and log in with
  `NuGet/login`.

### Checks on the release pull request

GitHub starts no checks of its own for a pull request opened or pushed with `GITHUB_TOKEN`. The runs wait for someone
to approve them. To have them run by themselves, give the workflow a token of a person or an App:

- **A fine-grained personal access token** with *Contents* and *Pull requests* read and write on the repository, saved
  as the `KEYBUMP_TOKEN` secret. The workflow above picks it up.
- **A GitHub App** with the same permissions. Its token lasts an hour, so mint it in the job and pass it on:

  ```yaml
  - id: app
    uses: actions/create-github-app-token@v2
    with:
      app-id: ${{ vars.KEYBUMP_APP_ID }}
      private-key: ${{ secrets.KEYBUMP_APP_KEY }}
  - uses: actions/checkout@v7
    with:
      token: ${{ steps.app.outputs.token }}
  # ...and GH_TOKEN: ${{ steps.app.outputs.token }} for the gh steps
  ```

## Moving a changelog onto KeyBump

1. Name your newest release the way KeyBump reads it: a `## <version>` heading, which may be bracketed. `latest`
   and the bumps start from it.
2. If the changelog has an `Unreleased` section, move its notes into a change (`dotnet keybump add`) and delete the
   heading.
3. Add `.keybump/config.json` if the defaults don't fit.
4. Wherever your contributing notes or agent instructions say to edit `CHANGELOG.md`, point them at
   `dotnet keybump add`. Point your release steps at `dotnet keybump release`, or at the workflow above.

Releases already in the changelog stay as they are.
