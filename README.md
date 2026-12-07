# KeyBump

Changesets for .NET repositories whose packages ship in lockstep. Each pull request adds a small markdown file under
`.keybump/` saying what changed and how big a change it is. A release works out the next version from those bumps,
merges the files into `CHANGELOG.md`, and deletes them. Branches never edit the changelog itself, so they never
conflict there.

KeyBump never writes a version into a project file: the version lives in the changelog and the tag, and your pack
command builds with it. In CI, `keybump release-pr` and `keybump publish` open the release pull request and publish
what's merged, each in a worktree of its own; they run only in GitHub Actions.

## How it works

1. **A change.** A pull request adds `.keybump/<name>.md` (`dotnet keybump add --bump minor`) with its bump and what
   changed, in the changelog's words.
2. **CI holds it.** `dotnet keybump check --base origin/main` fails a pull request that touches `src/` without one, and
   any change that's malformed or links to nothing.
3. **A release.** `dotnet keybump release` works out the version (the last release plus the largest bump), writes it
   into `CHANGELOG.md` and deletes the changes. Run it yourself, or let a workflow open a release pull request for it
   ([below](#releasing-in-ci)).
4. **Publishing.** Once the release is merged, your workflow finds each release not yet tagged (`keybump plan`),
   packs it from the commit that made it, pushes it, and only then tags it `v<version>`: the tag is what says it's
   published.

## Install

Requires the .NET 10 SDK and git.

```shell
dotnet dnx KeyBump init
```

`init` pins KeyBump in the repository's own tool manifest (or keeps a pin that's there; `--force` updates it), then
writes `.keybump/` (a config with the defaults, and a README for whoever opens the folder) and two workflows:
`keybump.yml`, which checks each pull request, and `publish.yml`, which releases through the actions at this
KeyBump's version, on the repository's default branch (`--branch` names another) and its configured solution. It
keeps any file that's already there (`--force` rewrites it), and pins first, so a pin that fails leaves nothing half
written. Then it repeats what `keybump check` and `keybump unpublished` say of the repository, and lists what needs
a person: the first release, if there's none, and the GitHub and nuget.org settings. Without a `global.json`, the
workflows set up .NET 10.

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
| `init [--force] [--no-tool]` | Sets a repository up (above). `--no-tool` leaves the tool manifest alone. |
| `add [slug] [--bump major\|minor\|patch]` | Writes `.keybump/<slug>.md` with the sections listed in a comment. The slug defaults to the branch name, the bump to `patch`. |
| `check [--base <ref>]` | Validates every change and the changelog. With `--base`, a watched path changed since the merge base also needs a change added, edited or deleted, or a new dated release. |
| `release [<version> \| --pre <id>] (--summary <text> \| --summary-file <path> \| --summary-from <ref> \| --draft) [--date yyyy-MM-dd] [--dry-run]` | Merges every change into the changelog and deletes them. `--summary-from` keeps the opening paragraph written on another branch's draft of the same release, and falls back to a draft. |
| `latest [--notes [--link-base <url>] \| --commit]` | Prints the newest release's version, its entry, or the commit where it was complete on main. |
| `notes <version> [--link-base <url>]` | Prints a release's entry, from the archive too. `--link-base` makes its relative links absolute, with `{version}` filled in: `https://github.com/owner/repo/blob/v{version}/`. |
| `plan [--base <branch>]` | Prints `pending=true\|false` and `releases=<json>` as GitHub output lines, for a workflow to decide on: with `--base`, from that branch's fetched tip and origin's tags; without, from `HEAD` and this checkout's tags. The plan action passes the run's branch. |
| `release-pr [--base <branch>] [--branch keybump/release]` | GitHub Actions only. In a worktree of `<branch>`'s fetched tip (the run's branch by default), drafts the release and opens or updates its pull request, keeping the opening paragraph written there; closes it, and deletes its branch, when nothing is left to release. Needs `GH_TOKEN`; reads no history. |
| `publish [--base <branch>] [--pack <shell>] [--configuration Release] [--source <feed>] [--link-base <url>]` | GitHub Actions only. Decides from `<branch>`'s fetched tip, then publishes each untagged release in a worktree of its own commit: check, `pack` (with `$VERSION`, `$OUT`, `$SOLUTION` and `$TEST_RUNNER`), exactly the packages that commit ships (packable in `--configuration`, or config's list) verified with their symbols, each pushed on its own (`NUGET_API_KEY`), then the tag and GitHub release (a prerelease for a prerelease version). Needs full history. |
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

# Every change well-formed, and a pull request that touches a watched path adds one. The no-changelog label lifts
# that requirement, never the validation.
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
a GitHub release. Three actions do the work, and each installs the KeyBump of its own version:

```yaml
# .github/workflows/publish.yml
name: Publish

# Every push to main: pending changes become a release pull request, and each release merged but not yet
# tagged is published from the commit that made it, oldest first. nuget.org Trusted Publishing is bound to this
# file's name and the nuget environment.
on:
  push:
    branches: ['main']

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
      - id: plan
        uses: rkingon/dotnet-keybump/actions/plan@v0.4.1

  # Every run, whatever plan decided: it drafts the release when changes wait, and withdraws its pull request
  # when none do; neither reads history.
  release-pr:
    runs-on: ubuntu-latest
    permissions:
      contents: write
      pull-requests: write
    steps:
      - uses: actions/checkout@v7
        with:
          token: ${{ secrets.KEYBUMP_TOKEN || github.token }}
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      - uses: rkingon/dotnet-keybump/actions/release-pr@v0.4.1
        with:
          github-token: ${{ secrets.KEYBUMP_TOKEN || github.token }}

  publish:
    needs: plan
    if: fromJSON(needs.plan.outputs.releases || '[]')[0] != null
    runs-on: ubuntu-latest
    environment: nuget
    permissions:
      contents: write
      id-token: write
    steps:
      - uses: actions/checkout@v7
        with:
          fetch-depth: 0
      - uses: actions/setup-dotnet@v6
        with:
          global-json-file: global.json
      - id: login
        uses: NuGet/login@v1
        with:
          user: ${{ vars.NUGET_USER }}
      - uses: rkingon/dotnet-keybump/actions/publish@v0.4.1
        with:
          nuget-api-key: ${{ steps.login.outputs.NUGET_API_KEY }}
          github-token: ${{ secrets.KEYBUMP_TOKEN || github.token }}
          pack: |
            dotnet build ${SOLUTION:+"$SOLUTION"} -c Release -p:Version="$VERSION"
            # The runner the release's own global.json names; Microsoft.Testing.Platform takes a solution by --solution.
            if [ "$TEST_RUNNER" = Microsoft.Testing.Platform ]; then
              dotnet test ${SOLUTION:+--solution "$SOLUTION"} -c Release --no-build
            else
              dotnet test ${SOLUTION:+"$SOLUTION"} -c Release --no-build
            fi
            dotnet pack ${SOLUTION:+"$SOLUTION"} -c Release --no-build -p:Version="$VERSION" -o "$OUT"
```

| Action | Inputs | |
| --- | --- | --- |
| `actions/plan` | `base` (the branch the run is on) | Outputs `pending` (`"true"` when changes wait in `.keybump/`) and `releases` (JSON, `[{ "version", "commit" }]`, oldest first). |
| `actions/release-pr` | `github-token`, `branch`, `base` | `keybump release-pr`, on every push: drafts the release from the base's tip and opens, updates or (when nothing is left) closes its pull request. It reads no history, so a shallow checkout serves, and pushes with the checkout's credentials. |
| `actions/publish` | `nuget-api-key`, `pack`, `configuration`, `source`, `link-base`, `base`, `github-token` | `keybump publish`: each release it finds unpublished (so a rerun resumes where the last stopped), from its own commit. `pack` runs in that tree and leaves its packages in `$OUT`; build and test there too. It's given `$VERSION`, `$SOLUTION` (the solution that tree names, empty when config lists the packages and the root has no one solution) and `$TEST_RUNNER` (`Microsoft.Testing.Platform` or `VSTest`, from that tree's global.json, which decides how `dotnet test` takes a solution). Nothing is pushed unless exactly the packages the commit ships are there, at that version. |

An input left empty takes KeyBump's own default, as the command reference gives it.

Each installs exactly the KeyBump its version ref names (`@v0.4.1` → 0.4.1) and runs one command of it; at a ref
that isn't a version (a branch, a commit) it fails rather than guess which KeyBump to run. Each also takes `keybump-dll`, a built `keybump.dll` to run instead,
which is how KeyBump releases itself with its own build.

- **Each release ships from its own commit**: the first commit on main (following first parents) where its entry is
  in the changelog and isn't a draft. A merge commit, a squash or a rebase all resolve to where the release became
  whole, and nothing merged later changes it. A release that was removed and put back counts from when it came back.
  Archived releases keep their place, and a renamed changelog is followed when git detects the rename (it compares
  content, so rename it in a commit of its own).
- **Releases are published in order** and stop at the first failure, so no tag gets ahead of a release that didn't
  ship. Tagging comes last: a push to nuget.org that fails is retried by the next run (`--skip-duplicate`).
- **Before the first `v<version>` tag**, only the newest release counts, so untagged history from before KeyBump is
  never published.
- **The plan fails** rather than guess: when the clone is shallow (use `fetch-depth: 0`), when the newest release was
  merged as a draft, or when a release's own commit can't be told (it first appeared alongside another, or straight in
  the archive). Tag that one by hand and push the tag: `git tag v<version> <commit> && git push origin v<version>`.
- **The release pull request keeps your summary.** A push to main rebuilds it from main and keeps the opening
  paragraph you wrote. It only pushes over the branch it read from, so an edit made in the meantime is never lost.
- **Allow Actions to open pull requests:** turn on *Settings → Actions → General → Allow GitHub Actions to create and
  approve pull requests*.
- **Trusted Publishing works**, because the actions run as steps of your own `publish.yml`, which is the workflow
  nuget.org trusts. For an API key instead, pass a secret as `nuget-api-key` and drop the login step.

### What it doesn't do

- **Submodules:** `publish` builds each release in a worktree of its own commit and doesn't check submodules out; a
  release whose tree holds a submodule (a gitlink, whatever `.gitmodules` says) stops with a message.
- **Feeds:** `--source` is a feed's URL, or a folder outside the repository by its absolute path. A feed's name, or a
  relative path, would resolve inside the release's worktree, so it's refused. A folder feed keeps no symbol packages
  (NuGet skips them there), and a retry may replace a package it already holds.
- **Symbols:** `.snupkg` only. A legacy `.symbols.nupkg` stops the release with what to change.
- **Credentials:** once it has found the repository, `publish` takes the NuGet key, `GH_TOKEN`/`GITHUB_TOKEN` and the
  job's OIDC request token out of the environment of everything it starts (MSBuild, git, the pack and what the build
  and tests load); only the push and `gh` get them. `actions/checkout` still leaves its token in the clone's git config: where the repository can be
  fetched without it, `persist-credentials: false` on the publish job's checkout takes that away too.
- **The NuGet key's hour:** Trusted Publishing's key lasts an hour from the login step. A backlog that outlasts it fails
  at its next push; the next run logs in again and resumes at the first release left untagged.
- **A release made by hand:** `release-pr` rebuilds its branch from the base on every push and keeps only the opening
  paragraph. A release that needs more on its branch (files moved, snapshots taken) is made with `keybump release` on a
  branch of your own; leave the `release-pr` job out, and `publish` still publishes it when it merges.
- **Action refs:** the actions install the KeyBump their tag names, so they're used at a tag (`@v1.2.3`), not a
  commit SHA.
- **Windows:** unproven. CI runs Linux and macOS; the test harness is bash.
- **Version refs:** an action used at `@v1.2.3` installs KeyBump 1.2.3. That ref is trusted to be the release's tag; a
  branch named `v1.2.3` would install the same.
- **Approval:** with an environment that needs approval, `publish` decides what to publish when it runs, after
  approval: a release merged while it waited is published in that run too.

### Checks on the release pull request

GitHub starts no checks of its own for a pull request opened or pushed with `GITHUB_TOKEN`. The runs wait for someone
to approve them. To have them run by themselves, give the workflow a token of a person or an App:

- **A fine-grained personal access token** with *Contents* and *Pull requests* read and write on the repository, saved
  as the `KEYBUMP_TOKEN` secret. The workflow above picks it up, for the release pull request and for the tag. Add
  *Workflows* write if a release's commit can have workflow files that differ from the base's tip: GitHub refuses to
  tag such a commit for a token without it, `GITHUB_TOKEN` included.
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
  - uses: rkingon/dotnet-keybump/actions/release-pr@v0.4.1
    with:
      github-token: ${{ steps.app.outputs.token }}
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
