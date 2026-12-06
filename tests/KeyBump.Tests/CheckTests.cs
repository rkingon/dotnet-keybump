namespace KeyBump.Tests;

public sealed class CheckTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public CheckTests()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"], "watch": ["src/**", "Directory.*.props"] }""")
            .Write("src/Acme/A.cs", "class A {}")
            .Write("CHANGELOG.md", "# Changelog\n\n## 0.1.0 (2026-01-01)\n\nFirst.\n")
            .Commit();
    }

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task A_watched_change_without_a_change_fails()
    {
        _repo.Git("checkout", "-q", "-b", "feature");
        _repo.Write("src/Acme/A.cs", "class A { int x; }").Commit();

        var result = await _repo.RunAsync("check", "--base", "main");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("src/Acme/A.cs changed since main", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_watched_change_with_a_change_passes()
    {
        _repo.Git("checkout", "-q", "-b", "feature");
        _repo.Write("Directory.Build.props", "<Project />").Write(".keybump/feature.md", "## Acme\n- a\n").Commit();

        Assert.Equal(0, (await _repo.RunAsync("check", "--base", "main")).ExitCode);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task Editing_or_deleting_an_unreleased_change_describes_the_pull_request(string how)
    {
        _repo.Write(".keybump/feature.md", "## Acme\n- a\n").Commit();
        _repo.Git("checkout", "-q", "-b", "follow-up");
        _repo.Write("src/Acme/A.cs", "class A { int y; }");
        if (how == "edit")
        {
            _repo.Write(".keybump/feature.md", "## Acme\n- a, and its follow-up\n");
        }
        else
        {
            File.Delete(_repo.Path(".keybump/feature.md"));
        }

        _repo.Commit();

        Assert.Equal(0, (await _repo.RunAsync("check", "--base", "main")).ExitCode);
    }

    [Fact]
    public async Task An_unwatched_change_needs_none()
    {
        _repo.Git("checkout", "-q", "-b", "feature");
        _repo.Write("README.md", "hi").Commit();

        Assert.Equal(0, (await _repo.RunAsync("check", "--base", "main")).ExitCode);
    }

    [Fact]
    public async Task Uncommitted_changes_dont_count()
    {
        _repo.Git("checkout", "-q", "-b", "feature");
        _repo.Write("src/Acme/A.cs", "class A { int x; }").Commit();
        _repo.Write(".keybump/feature.md", "## Acme\n- a\n");

        Assert.Equal(1, (await _repo.RunAsync("check", "--base", "main")).ExitCode);
    }

    [Fact]
    public async Task A_release_branch_into_main_passes_by_its_release()
    {
        _repo.Git("checkout", "-q", "-b", "release/0.2.0");
        _repo.Git("checkout", "-q", "-b", "feature");
        _repo.Write("src/Acme/A.cs", "class A { int x; }").Write(".keybump/feature.md", "## Acme\n- a\n").Commit();
        Assert.Equal(0, (await _repo.RunAsync("check", "--base", "release/0.2.0")).ExitCode);

        _repo.Git("checkout", "-q", "release/0.2.0");
        _repo.Git("merge", "-q", "--ff-only", "feature");
        Assert.Equal(0, (await _repo.RunAsync("release", "0.2.0", "--summary", "Second.", "--date", "2026-02-01")).ExitCode);
        _repo.Commit("Release 0.2.0");

        Assert.Equal(0, (await _repo.RunAsync("check", "--base", "main")).ExitCode);
    }

    [Theory]
    [InlineData("## 0.2.0 draft\n")]
    [InlineData("```\n## 0.2.0 (2026-02-01)\n```\n")]
    [InlineData("## 0.1.0 (2026-01-09)\n")]
    public async Task Only_a_new_dated_release_stands_in_for_a_change(string heading)
    {
        _repo.Git("checkout", "-q", "-b", "feature");
        _repo.Write("src/Acme/A.cs", "class A { int x; }")
            .Write("CHANGELOG.md", $"# Changelog\n\n{heading}\nText.\n\n## 0.1.0 (2026-01-01)\n\nFirst.\n")
            .Commit();

        Assert.Equal(1, (await _repo.RunAsync("check", "--base", "main")).ExitCode);
    }

    [Fact]
    public async Task Validation_runs_without_a_base()
    {
        _repo.Write(".keybump/x.md", "## Nope\n- a\n");

        var result = await _repo.RunAsync("check");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("\"Nope\" isn't a section", result.Error, StringComparison.Ordinal);
    }
}
