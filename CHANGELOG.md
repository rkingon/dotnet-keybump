# Changelog

## 0.4.1 (2026-12-07)

Hardening from the first repositories to release through the actions. Credentials stay with what needs them: the pack, MSBuild and git never see the NuGet key or the GitHub token. Each release is packed with its own test runner, and the release pull request is never decided from a stale read. Solution and package names are read as written.

### KeyBump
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

### Docs
- **[What it doesn't do](README.md#what-it-doesnt-do):** a release made by hand on its own branch (leave `release-pr`
  out), action refs are tags, the NuGet key's hour, credentials, and Windows.

## 0.4.0 (2026-12-06)

Releasing moves into CI. Three GitHub Actions (plan, release-pr and publish) run the whole flow: pending changes become a release pull request, a person writes what the release is and merges it, and the merge publishes each package, then tags and releases from the commit that made it. `keybump init` sets a repository up for all of it in one command.

### KeyBump
- **`keybump init [--force] [--no-tool] [--branch <name>]`:** sets a repository up: KeyBump pinned in its own tool
  manifest, `.keybump/` with a config of the defaults and a README, and the check and publish workflows on the
  actions at this KeyBump's version and its default branch. Their pack builds the solution each release's own tree
  names (`$SOLUTION`), and tests it as global.json's test runner takes a solution. Files already there are kept unless
  forced, and the pin comes first, so a failed one writes nothing. It ends with what `keybump check` and `keybump
  unpublished` say of the repository, and what needs a person.
- **GitHub Actions for releasing in CI:** `actions/plan`, `actions/release-pr` and `actions/publish`, used as
  `rkingon/dotnet-keybump/actions/<name>@v<version>`. Each installs exactly the KeyBump its tag names, outside the
  checkout, and runs one command of it. The workflow `init` writes is checkout, setup, the actions and your `pack`.
- **`keybump release-pr`** (GitHub Actions only, on every push, whatever plan decided): in a worktree of the base's
  fetched tip, drafts the release, keeps the opening paragraph written on the release branch, pushes only over the
  branch it read, and opens or updates the pull request; when the changes were withdrawn, closes it and deletes its
  branch. It only touches the base's own release branch: a release pull request into the base comes from it, its tip
  is KeyBump's release commit for that base, or a release pull request was merged from exactly that tip.
- **`keybump publish`** (GitHub Actions only): decides from the base's fetched tip and origin's tags, then publishes
  each untagged release in a worktree of its own commit, oldest first: that tree's check, what it ships settled before
  the pack runs (packable in the pack's configuration and version, multi-target projects included, or config's list),
  the pack (told the release's solution as `$SOLUTION`), exactly those packages verified with their `.snupkg` symbols,
  each pushed on its own, then the tag and GitHub release (a prerelease for a prerelease version). A rerun resumes
  where the last stopped. See the README for what it doesn't do.
- **`keybump plan [--base <branch>]`:** `pending` and `releases` as GitHub output lines, decided from the branch's
  fetched tip, for a workflow to decide on.

### Docs
- **[Install](README.md#install):** `dotnet dnx KeyBump init`.

## 0.3.0 (2026-12-06)

Each release is now published from the commit that made it, oldest first, so a failed or replaced run can no longer ship later code under its version. Below 1.0 a `major` bump moves like a `minor`; a rebuilt release pull request keeps the summary you wrote; and release notes get absolute links.

**Upgrading:**

- **Publishing workflows should publish from `keybump unpublished --json`,** each release from its own commit, not the
  commit that started the run: a failed or replaced run used to ship later code under the release's version. The
  README's workflow shows the shape.

### KeyBump
- **Below 1.0, a `major` bump moves the version like a `minor`** (`initialDevelopment`, on by default), so 1.0.0 comes
  only when it's named. Change files keep their `major`, and it still leads its section.
- **`"pre"` in config:** the prerelease line a worked-out version stays on, without `--pre`; going final is deleting it
  on main.
- **`release --summary-from <ref>`:** a rebuilt release keeps the opening paragraph written on that branch, and falls
  back to a draft.
- **`keybump notes <version> [--link-base <url>]`:** a release's entry, from the archive too, its relative links made
  absolute (`{version}` filled in) for a GitHub release or a pull request; `latest --notes` takes `--link-base` too.
- **`keybump unpublished [--json]`:** each release after the newest one tagged `v<version>`, oldest first, with the
  first commit on main where it was complete. Merges, squashes and rebases resolve alike, archived releases keep their
  place, and a renamed changelog is followed. It fails rather than guess: a shallow clone, a release merged as a
  draft, or one whose own commit can't be told.
- **`keybump latest --commit`:** the newest release's commit, the same way.

### Docs
- **[Releasing in CI](README.md#releasing-in-ci):** each release published from its own commit, the release pull
  request kept across rebuilds, and its checks started by a personal or App token.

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
