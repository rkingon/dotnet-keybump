namespace KeyBump.Tests;

public sealed class NotesAndSummaryTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public NotesAndSummaryTests() => _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""")
        .Write("CHANGELOG.md", "# Changelog\n\n## 0.2.0 (2026-01-02)\n\nSecond ([guide](docs/retries.md#budgets), [up](docs/../README.md), [site](https://example.com/x.md), [top](#top)).\n\n## 0.1.0 (2026-01-01)\n\nFirst.\n")
        .Commit();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Notes_links_are_made_absolute_with_the_version_filled_in()
    {
        var result = await _repo.RunAsync("notes", "0.2.0", "--link-base", "https://github.com/o/r/blob/v{version}/");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[guide](https://github.com/o/r/blob/v0.2.0/docs/retries.md#budgets)", result.Output, StringComparison.Ordinal);
        Assert.Contains("[up](https://github.com/o/r/blob/v0.2.0/README.md)", result.Output, StringComparison.Ordinal);
        Assert.Contains("[site](https://example.com/x.md)", result.Output, StringComparison.Ordinal);
        Assert.Contains("[top](#top)", result.Output, StringComparison.Ordinal);
        Assert.Equal(result.Output, (await _repo.RunAsync("latest", "--notes", "--link-base", "https://github.com/o/r/blob/v{version}/")).Output);
    }

    [Fact]
    public async Task Notes_of_an_archived_release_read_from_the_archive()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "archive": { "keep": 1, "directory": "docs/changelog" } }""")
            .Write(".keybump/a.md", "---\nbump: patch\n---\n## Acme\n- a\n");
        await _repo.RunAsync("release", "--summary", "Third.");

        var result = await _repo.RunAsync("notes", "0.2.0", "--link-base", "https://x/");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[guide](https://x/docs/retries.md#budgets)", result.Output, StringComparison.Ordinal);
        Assert.Equal(2, (await _repo.RunAsync("notes", "9.9.9")).ExitCode);
    }

    [Fact]
    public async Task A_link_base_ends_in_a_slash()
    {
        Assert.Equal(2, (await _repo.RunAsync("notes", "0.2.0", "--link-base", "https://x")).ExitCode);
        Assert.Equal(2, (await _repo.RunAsync("latest", "--link-base", "https://x/")).ExitCode);
    }

    [Theory]
    [InlineData("Kept, with a fence:\n\n```md\n### not a section\n```", "Kept, with a fence:\n\n```md\n### not a section\n```")]
    [InlineData(null, "TODO(keybump): what this release is.")]
    public async Task A_rebuilt_release_keeps_the_summary_a_person_wrote(string? written, string expected)
    {
        _repo.Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n").Commit();
        _repo.Git("checkout", "-q", "-b", "keybump/release");
        await _repo.RunAsync("release", "--draft");
        if (written is not null)
        {
            _repo.Write("CHANGELOG.md", _repo.Read("CHANGELOG.md").Replace(global::KeyBump.Changelog.Draft, written, StringComparison.Ordinal));
        }

        _repo.Commit("release");
        _repo.Git("checkout", "-q", "main");
        _repo.Write(".keybump/b.md", "---\nbump: patch\n---\n## Acme\n- b\n").Commit();

        var result = await _repo.RunAsync("release", "--summary-from", "keybump/release");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains($"## 0.3.0 (", _repo.Read("CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains($")\n\n{expected}\n\n### Acme\n- a\n- b\n", _repo.Read("CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_summary_is_kept_from_where_that_branch_keeps_its_changelog()
    {
        _repo.Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n").Commit();
        _repo.Git("checkout", "-q", "-b", "keybump/release");
        await _repo.RunAsync("release", "--summary", "Written by a person.");
        _repo.Commit("release");
        _repo.Git("checkout", "-q", "main");
        Directory.CreateDirectory(_repo.Path("docs"));
        _repo.Git("mv", "CHANGELOG.md", "docs/CHANGELOG.md");
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "changelog": "docs/CHANGELOG.md" }""").Commit("move it");

        var result = await _repo.RunAsync("release", "--summary-from", "keybump/release", "--dry-run");

        Assert.Contains("\n\nWritten by a person.\n", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_summary_from_a_release_already_made_or_a_missing_branch_is_a_draft()
    {
        _repo.Git("branch", "keybump/release");
        _repo.Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n").Commit();

        await _repo.RunAsync("release", "--summary-from", "keybump/release", "--dry-run");
        var stale = await _repo.RunAsync("release", "--summary-from", "keybump/release", "--dry-run");
        var missing = await _repo.RunAsync("release", "--summary-from", "origin/nowhere", "--dry-run");

        Assert.Contains(global::KeyBump.Changelog.Draft, stale.Output, StringComparison.Ordinal);
        Assert.Contains(global::KeyBump.Changelog.Draft, missing.Output, StringComparison.Ordinal);
        Assert.Contains("one of", (await _repo.RunAsync("release", "--summary-from", "x", "--summary", "y")).Error, StringComparison.Ordinal);
    }
}
