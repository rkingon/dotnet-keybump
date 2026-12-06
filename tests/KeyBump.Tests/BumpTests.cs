namespace KeyBump.Tests;

public sealed class BumpTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    [Theory]
    [InlineData("1.2.3", "patch", null, "1.2.4")]
    [InlineData("1.2.3", "minor", null, "1.3.0")]
    [InlineData("1.2.3", "major", null, "2.0.0")]
    [InlineData("1.0.0-rc.1", "minor", null, "1.0.0")]
    [InlineData("1.0.0-rc.1", "major", null, "1.0.0")]
    [InlineData("1.2.3-rc.1", "minor", null, "1.3.0")]
    [InlineData("1.0.0-rc.1", "patch", "rc", "1.0.0-rc.2")]
    [InlineData("1.0.0-rc.1", "minor", "rc", "1.0.0-rc.2")]
    [InlineData("1.0.0-alpha.2.5", "patch", "alpha", "1.0.0-alpha.2.6")]
    [InlineData("1.0.1-alpha.2.5", "minor", "alpha", "1.1.0-alpha.1")]
    [InlineData("0.2.0-alpha.5", "patch", "rc", "0.2.0-rc.1")]
    [InlineData("1.0.0", "minor", "beta", "1.1.0-beta.1")]
    [InlineData("1.0.0-rc", "patch", "rc", "1.0.0-rc.1")]
    public void The_next_version(string last, string bump, string? pre, string next) =>
        Assert.Equal(next, Versioning.Next(last, Versioning.TryParseBump(bump, out var parsed) ? parsed : throw new ArgumentException(bump), pre));

    [Theory]
    [InlineData("---\nbump: minor\n---\n## A\n- a\n", null)]
    [InlineData("---\nbump: huge\n---\n## A\n- a\n", "bump \"huge\" isn't one")]
    [InlineData("---\nscope: x\n---\n## A\n- a\n", "\"scope\" isn't a change's setting")]
    [InlineData("---\nbump: minor\n## A\n- a\n", "never closed")]
    public void A_bump_is_read_from_the_opening_block(string text, string? message)
    {
        var errors = new List<string>();
        var change = ChangeFile.Parse(".keybump/x.md", text, errors);
        if (message is null)
        {
            Assert.Empty(errors);
            Assert.Equal(Bump.Minor, change.Bump);
            Assert.Equal(4, change.Sections.Single().Line);
        }
        else
        {
            Assert.Contains(errors, e => e.Contains(message, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_largest_bump_moves_the_last_release()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""")
            .Write(".keybump/a.md", "---\nbump: patch\n---\n## Acme\n- a fix\n")
            .Write(".keybump/b.md", "---\nbump: minor\n---\n## Acme\n- a feature\n")
            .Write("CHANGELOG.md", "# Changelog\n\n## [1.0.0-rc.1]\n\nRC.\n\n## [0.2.0-alpha.5] - 2026-11-27\n\nOld.\n");

        var preview = await _repo.RunAsync("release", "--dry-run");
        Assert.StartsWith("keybump: 1.0.0 (minor from 1.0.0-rc.1)", preview.Output, StringComparison.Ordinal);

        var result = await _repo.RunAsync("release", "--summary", "Acme 1.0.", "--date", "2026-12-10");
        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("# Changelog\n\n## 1.0.0 (2026-12-10)\n", _repo.Read("CHANGELOG.md"), StringComparison.Ordinal);

        _repo.Write(".keybump/c.md", "---\nbump: major\n---\n## Acme\n- a break\n");
        await _repo.RunAsync("release", "--summary", "Two.", "--date", "2026-12-11");
        Assert.StartsWith("# Changelog\n\n## 2.0.0 (2026-12-11)\n", _repo.Read("CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_prerelease_line_counts_on()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""")
            .Write(".keybump/a.md", "---\nbump: patch\n---\n## Acme\n- a\n")
            .Write("CHANGELOG.md", "# Changelog\n\n## 2.0.0-alpha.3 (2026-12-05)\n\nBefore.\n");

        var result = await _repo.RunAsync("release", "--pre", "alpha", "--summary", "x", "--date", "2026-12-06");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("2.0.0-alpha.4 (patch from 2.0.0-alpha.3)", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_named_version_needs_no_bumps()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""").Write(".keybump/a.md", "## Acme\n- a\n");
        Assert.Equal(0, (await _repo.RunAsync("release", "0.0.1-alpha.7", "--summary", "x")).ExitCode);
    }

    [Fact]
    public async Task A_worked_out_version_needs_every_bump_and_a_release_before()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""")
            .Write(".keybump/a.md", "---\nbump: minor\n---\n## Acme\n- a\n")
            .Write(".keybump/b.md", "## Acme\n- b\n");

        var unbumped = await _repo.RunAsync("release", "--summary", "x");
        Assert.Contains("these have none: .keybump/b.md", unbumped.Error, StringComparison.Ordinal);

        _repo.Write(".keybump/b.md", "---\nbump: patch\n---\n## Acme\n- b\n");
        var first = await _repo.RunAsync("release", "--summary", "x");
        Assert.Contains("no release to bump from", first.Error, StringComparison.Ordinal);

        var both = await _repo.RunAsync("release", "1.0.0", "--pre", "rc", "--summary", "x");
        Assert.Contains("not both", both.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Add_writes_the_bump_asked_for()
    {
        _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""");

        await _repo.RunAsync("add", "x", "--bump", "major");

        Assert.StartsWith("---\nbump: major\n---\n", _repo.Read(".keybump/x.md"), StringComparison.Ordinal);
        Assert.Equal(2, (await _repo.RunAsync("add", "y", "--bump", "huge")).ExitCode);
    }
}
