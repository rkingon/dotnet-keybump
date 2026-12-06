namespace KeyBump.Tests;

public sealed class ReleaseFlowTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public ReleaseFlowTests() => _repo.Write(".keybump/config.json", """{ "packages": ["Acme", "Acme.Http"] }""")
        .Write("CHANGELOG.md", "# Changelog\n\n## 1.0.0 (2026-01-01)\n\nFirst.\n\n### Acme\n- one\n");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task A_draft_fails_check_until_its_written()
    {
        _repo.Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- two\n");

        Assert.Equal(0, (await _repo.RunAsync("release", "--draft", "--date", "2026-02-01")).ExitCode);
        Assert.Contains($"## 1.1.0 (2026-02-01)\n\n{Changelog.Draft}\n", _repo.Read("CHANGELOG.md"), StringComparison.Ordinal);

        var check = await _repo.RunAsync("check");
        Assert.Equal(1, check.ExitCode);
        Assert.Contains("still \"TODO(keybump)", check.Error, StringComparison.Ordinal);

        _repo.Write(".keybump/b.md", "---\nbump: patch\n---\n## Acme\n- three\n");
        Assert.Contains("draft release still to write", (await _repo.RunAsync("release", "--summary", "x")).Error, StringComparison.Ordinal);

        _repo.Write("CHANGELOG.md", _repo.Read("CHANGELOG.md").Replace(Changelog.Draft, "Two.", StringComparison.Ordinal));
        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);
    }

    [Fact]
    public async Task Notes_that_quote_the_draft_line_arent_a_draft()
    {
        _repo.Write(".keybump/a.md", $"---\nbump: minor\n---\n## Acme\n- **`--draft`:** writes `{Changelog.Draft}` for a person.\n");

        Assert.Equal(0, (await _repo.RunAsync("release", "--summary", "Two.")).ExitCode);
        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);
    }

    [Fact]
    public async Task Latest_prints_the_newest_release_and_its_notes()
    {
        var version = await _repo.RunAsync("latest");
        var notes = await _repo.RunAsync("latest", "--notes");

        Assert.Equal("1.0.0\n", version.Output.ReplaceLineEndings("\n"));
        Assert.Equal("## 1.0.0 (2026-01-01)\n\nFirst.\n\n### Acme\n- one\n", notes.Output.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Latest_without_a_release_is_an_error()
    {
        _repo.Write("CHANGELOG.md", "# Changelog\n");
        Assert.Equal(2, (await _repo.RunAsync("latest")).ExitCode);
    }

    [Fact]
    public async Task Links_must_lead_somewhere_from_the_changelog()
    {
        _repo.Write("docs/retries.md", "# Retries\n")
            .Write(".keybump/a.md", """
                ## Acme
                - [guide](docs/retries.md#budgets), [site](https://example.com), [here](#top), `[not](a/link.md)`
                - [broken](docs/missing.md) and [up](../docs/retries.md)

                ```md
                [fenced](nowhere.md)
                ```

                [ref]: docs/gone.md
                """);

        var result = await _repo.RunAsync("check");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(".keybump/a.md:3: \"docs/missing.md\" leads nowhere", result.Error, StringComparison.Ordinal);
        Assert.Contains(".keybump/a.md:3: \"../docs/retries.md\" leads nowhere", result.Error, StringComparison.Ordinal);
        Assert.Contains(".keybump/a.md:9: \"docs/gone.md\" leads nowhere", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("retries.md#budgets\"", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("nowhere.md", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("a/link.md", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_largest_bumps_lead_and_repeated_notes_appear_once()
    {
        _repo.Write(".keybump/a-fix.md", "---\nbump: patch\n---\n## Upgrading\n- **No schema changes.**\n\n## Acme\n- a fix\n")
            .Write(".keybump/b-break.md", "---\nbump: major\n---\n## Upgrading\n- **No schema changes.**\n- **`Old` is gone:** call `New`.\n\n## Acme\n- a break\n  continued\n")
            .Write(".keybump/c-feature.md", "---\nbump: minor\n---\n## Acme\n- a feature\n");

        await _repo.RunAsync("release", "--summary", "Two.", "--date", "2026-02-01");

        Assert.StartsWith("""
            # Changelog

            ## 2.0.0 (2026-02-01)

            Two.

            **Upgrading:**

            - **No schema changes.**
            - **`Old` is gone:** call `New`.

            ### Acme
            - a break
              continued
            - a feature
            - a fix

            ## 1.0.0
            """, _repo.Read("CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stamps_put_the_version_where_it_was_unknown()
    {
        _repo.Write(".keybump/config.json", """
                {
                  "packages": ["Acme"],
                  "stamp": [{ "files": ["docs/decisions/*.md"], "replace": "release: next", "with": "release: {version}" }]
                }
                """)
            .Write(".gitignore", "bin/\n")
            .Write("docs/decisions/new.md", "---\nstatus: built\nrelease: next\n---\n# New\n")
            .Write("docs/decisions/old.md", "---\nrelease: 1.0.0\n---\n")
            .Write("docs/other.md", "release: next\n")
            .Write("bin/docs/decisions/built.md", "release: next\n")
            .Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n");

        var preview = await _repo.RunAsync("release", "--dry-run");
        Assert.Contains("would stamp docs/decisions/new.md", preview.Output, StringComparison.Ordinal);
        Assert.Equal("---\nstatus: built\nrelease: next\n---\n# New\n", _repo.Read("docs/decisions/new.md"));

        var result = await _repo.RunAsync("release", "--summary", "x");

        Assert.Contains("1 stamped", result.Output, StringComparison.Ordinal);
        Assert.Equal("---\nstatus: built\nrelease: 1.1.0\n---\n# New\n", _repo.Read("docs/decisions/new.md"));
        Assert.Equal("release: next\n", _repo.Read("docs/other.md"));
        Assert.Equal("release: next\n", _repo.Read("bin/docs/decisions/built.md"));
    }

    [Fact]
    public async Task Older_releases_move_to_the_archive_with_their_links_rebased()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "archive": { "keep": 2, "directory": "docs/changelog" } }""")
            .Write("CHANGELOG.md", """
                # Changelog

                ## 1.1.0 (2026-01-03)

                Third ([guide](docs/retries.md#budgets)).

                ## 1.0.1 (2026-01-02)

                Second, see [the README](README.md) and [the site](https://example.com/docs/x.md).

                ```md
                [fenced](docs/x.md)
                ```

                ## 1.0.0 (2026-01-01)

                First ([decisions](docs/decisions/)).

                [ref]: docs/retries.md
                """)
            .Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n");

        var result = await _repo.RunAsync("release", "--summary", "Fourth.", "--date", "2026-01-04");

        Assert.Contains("2 archived", result.Output, StringComparison.Ordinal);
        var changelog = _repo.Read("CHANGELOG.md");
        Assert.Contains("## 1.2.0 (2026-01-04)", changelog, StringComparison.Ordinal);
        Assert.Contains("## 1.1.0 (2026-01-03)", changelog, StringComparison.Ordinal);
        Assert.DoesNotContain("## 1.0.1", changelog, StringComparison.Ordinal);
        Assert.EndsWith("Third ([guide](docs/retries.md#budgets)).\n", changelog, StringComparison.Ordinal);
        Assert.Equal("""
            ## 1.0.1 (2026-01-02)

            Second, see [the README](../../README.md) and [the site](https://example.com/docs/x.md).

            ```md
            [fenced](docs/x.md)
            ```

            """, _repo.Read("docs/changelog/1.0.1.md"));
        Assert.Equal("## 1.0.0 (2026-01-01)\n\nFirst ([decisions](../decisions/)).\n\n[ref]: ../retries.md\n", _repo.Read("docs/changelog/1.0.0.md"));

        _repo.Write(".keybump/b.md", "## Acme\n- b\n");
        Assert.Contains("already has 1.0.0", (await _repo.RunAsync("release", "1.0.0", "--summary", "x")).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_archive_never_overwrites()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "archive": { "keep": 1, "directory": "docs/changelog" } }""")
            .Write("docs/changelog/1.0.0.md", "hand-written\n")
            .Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n");

        var result = await _repo.RunAsync("release", "--summary", "x");

        Assert.Contains("docs/changelog/1.0.0.md already exists", result.Error, StringComparison.Ordinal);
        Assert.Equal("hand-written\n", _repo.Read("docs/changelog/1.0.0.md"));
        Assert.True(_repo.Exists(".keybump/a.md"));
    }

    [Theory]
    [InlineData("""{ "stamp": [{ "files": ["x"], "replace": "next", "with": "v" }] }""", "needs {version}")]
    [InlineData("""{ "stamp": [{ "files": ["x"], "replace": "next" }] }""", "needs \"with\"")]
    [InlineData("""{ "archive": { "keep": 0, "directory": "d" } }""", "at least 1")]
    [InlineData("""{ "archive": { "keep": 1, "dir": "d" } }""", "unknown key \"dir\"")]
    public async Task Malformed_rules_are_refused(string config, string message)
    {
        _repo.Write(".keybump/config.json", config);
        var result = await _repo.RunAsync("check");
        Assert.Equal(2, result.ExitCode);
        Assert.Contains(message, result.Error, StringComparison.Ordinal);
    }
}
