# Working on KeyBump

KeyBump merges changelog fragments (`.keybump/*.md`) into `CHANGELOG.md` for repositories whose packages ship in lockstep at
the version their tag names. It never writes a version into a project file. In GitHub Actions, `release-pr` and
`publish` open the release pull request and publish what merges, in worktrees of their own, never the caller's.

- A change here gets its own `.keybump/<slug>.md` (`dotnet run --project src/KeyBump.Cli -- add`); never edit `CHANGELOG.md`
  by hand. A push to main opens the release pull request (`publish.yml`); merging it publishes.
- `CliApp.RunAsync` is the only entry point: tests run it against a temp git repository (`TempRepo`), as a consumer's
  checkout would be.
- What a consumer writes is copied as written: the parser decides only where sections start, never rewrites them.
- Comments say why, never what.
