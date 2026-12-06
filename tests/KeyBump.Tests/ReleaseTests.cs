namespace KeyBump.Tests;

public sealed class ReleaseTests : IDisposable
{
    private const string PackagesConfig = """{ "packages": ["Acme", "Acme.Http", "Acme.Testing"] }""";

    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task A_release_renders_from_its_changes_exactly_as_written()
    {
        var expected = File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "release-entry.md"));
        var lines = expected.Split('\n');
        _repo.Write(".keybump/config.json", PackagesConfig)
            .Write(".keybump/summary.txt", string.Join('\n', lines[2..4]))
            .Write(".keybump/retry-budget.md", $"""
                ## Acme.Http
                {string.Join('\n', lines[11..^1])}

                ## Upgrading
                {string.Join('\n', lines[7..9])}
                """)
            .Write("CHANGELOG.md", "# Changelog\n\n## 2.3.1 (2026-11-20)\n\nBefore.\n");

        var result = await _repo.RunAsync("release", "2.4.0", "--summary-file", ".keybump/summary.txt", "--date", "2026-12-05");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"# Changelog\n\n{expected}\n## 2.3.1 (2026-11-20)\n\nBefore.\n", _repo.Read("CHANGELOG.md"));
        Assert.False(_repo.Exists(".keybump/retry-budget.md"));
        Assert.True(_repo.Exists(".keybump/config.json"));
    }

    [Fact]
    public async Task Changes_merge_in_section_order_then_filename_order()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["A", "B"], "sections": ["Upgrading", "@packages", "Docs", "Benchmarks"] }""")
            .Write(".keybump/b.md", "## Docs\n- from b\n\n## A\n- a from b\n")
            .Write(".keybump/a.md", "## Benchmarks\nProse from a.\n\nMore.\n\n## A\n- a from a\n\n## Docs\nParagraph from a.\n");

        var result = await _repo.RunAsync("release", "1.0.0", "--summary", "One.", "--date", "2026-01-02");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("""
            # Changelog

            ## 1.0.0 (2026-01-02)

            One.

            ### A
            - a from a
            - a from b

            ### Docs
            Paragraph from a.

            - from b

            ### Benchmarks
            Prose from a.

            More.

            """, _repo.Read("CHANGELOG.md"));
    }

    [Fact]
    public async Task One_bad_change_releases_nothing()
    {
        _repo.Write(".keybump/config.json", PackagesConfig)
            .Write(".keybump/good.md", "## Acme\n- fine\n")
            .Write(".keybump/bad.md", "## Documentation\n- typo\n")
            .Write("CHANGELOG.md", "# Changelog\n");

        foreach (var dryRun in new[] { true, false })
        {
            var result = await _repo.RunAsync(dryRun ? ["release", "1.0.0", "--dry-run"] : ["release", "1.0.0", "--summary", "x"]);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(".keybump/bad.md:1: \"Documentation\" isn't a section", result.Error, StringComparison.Ordinal);
        }

        Assert.Equal("# Changelog\n", _repo.Read("CHANGELOG.md"));
        Assert.True(_repo.Exists(".keybump/good.md"));
        Assert.True(_repo.Exists(".keybump/bad.md"));
    }

    [Fact]
    public async Task A_near_miss_is_named()
    {
        _repo.Write(".keybump/config.json", PackagesConfig).Write(".keybump/x.md", "## acme.http\n- a\n");
        var result = await _repo.RunAsync("check");
        Assert.Contains("did you mean \"Acme.Http\"?", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dry_run_prints_and_writes_nothing()
    {
        _repo.Write(".keybump/config.json", PackagesConfig).Write(".keybump/x.md", "## Acme\n- a\n");

        var result = await _repo.RunAsync("release", "1.0.0", "--dry-run", "--date", "2026-01-02");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("\n## 1.0.0 (2026-01-02)\n", result.Output, StringComparison.Ordinal);
        Assert.False(_repo.Exists("CHANGELOG.md"));
        Assert.True(_repo.Exists(".keybump/x.md"));
    }

    [Theory]
    [InlineData("v1.0.0", "isn't a release version")]
    [InlineData("1.0.0+abc", "isn't a release version")]
    [InlineData("1.0", "isn't a release version")]
    [InlineData("0.2.0-alpha.5", "already has 0.2.0-alpha.5")]
    [InlineData("1.0.0-rc.1", "already has 1.0.0-rc.1")]
    public async Task Versions_are_refused(string version, string message)
    {
        _repo.Write(".keybump/config.json", PackagesConfig)
            .Write(".keybump/x.md", "## Acme\n- a\n")
            .Write("CHANGELOG.md", "# Changelog\n\n## [1.0.0-rc.1]\n\nRC.\n\n## [0.2.0-alpha.5] - 2026-11-27\n\nOld.\n");

        var result = await _repo.RunAsync("release", version, "--summary", "x");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(message, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreleased_section_is_migrated_first()
    {
        _repo.Write(".keybump/config.json", PackagesConfig)
            .Write(".keybump/x.md", "## Acme\n- a\n")
            .Write("CHANGELOG.md", "# Changelog\n\n## [Unreleased]\n\n## [1.0.0-rc.1]\n");

        var result = await _repo.RunAsync("release", "1.0.0", "--summary", "x");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Unreleased section", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_release_needs_its_summary_and_its_changes()
    {
        _repo.Write(".keybump/config.json", PackagesConfig);
        var empty = await _repo.RunAsync("release", "1.0.0", "--summary", "x");
        Assert.Contains("No changes", empty.Error, StringComparison.Ordinal);

        _repo.Write(".keybump/x.md", "## Acme\n- a\n");
        var unsummarized = await _repo.RunAsync("release", "1.0.0");
        Assert.Equal(2, unsummarized.ExitCode);
        Assert.Contains("--summary", unsummarized.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task If_pending_makes_nothing_to_release_no_failure()
    {
        _repo.Write(".keybump/config.json", PackagesConfig);
        var result = await _repo.RunAsync("release", "--if-pending", "--draft");
        Assert.Equal(0, result.ExitCode);
        Assert.False(_repo.Exists("CHANGELOG.md"));
    }

    [Fact]
    public async Task A_missing_changelog_is_created()
    {
        _repo.Write(".keybump/config.json", PackagesConfig).Write(".keybump/x.md", "## Acme\n- a\n");

        await _repo.RunAsync("release", "1.0.0", "--summary", "First.", "--date", "2026-01-02");

        Assert.Equal("# Changelog\n\n## 1.0.0 (2026-01-02)\n\nFirst.\n\n### Acme\n- a\n", _repo.Read("CHANGELOG.md"));
    }

    [Fact]
    public async Task Changes_it_couldnt_delete_are_listed()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _repo.Write(".keybump/config.json", PackagesConfig).Write(".keybump/a.md", "## Acme\n- a\n").Write(".keybump/b.md", "## Acme\n- b\n");
        var directory = new DirectoryInfo(_repo.Path(".keybump"));
        File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var result = await _repo.RunAsync("release", "1.0.0", "--summary", "x");

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("1.0.0 is written to CHANGELOG.md", result.Error, StringComparison.Ordinal);
            Assert.Contains(".keybump/a.md", result.Error, StringComparison.Ordinal);
            Assert.Contains(".keybump/b.md", result.Error, StringComparison.Ordinal);
            Assert.Contains("## 1.0.0", _repo.Read("CHANGELOG.md"), StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
