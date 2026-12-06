namespace KeyBump.Tests;

public sealed class InitTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Init_sets_a_repository_up_and_a_second_run_keeps_it()
    {
        var first = await _repo.RunAsync("init", "--no-tool");

        Assert.Equal(0, first.ExitCode);
        foreach (var path in new[] { ".keybump/config.json", ".keybump/README.md", ".github/workflows/keybump.yml", ".github/workflows/publish.yml" })
        {
            Assert.True(_repo.Exists(path), path);
            Assert.Contains($"wrote    {path}", first.Output, StringComparison.Ordinal);
        }

        Assert.Contains("rkingon/dotnet-keybump/actions/publish@", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
        Assert.Contains("${{ needs.plan.outputs.releases }}", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
        Assert.Contains("no release yet", first.Output, StringComparison.Ordinal);

        // What it wrote is what KeyBump reads: the config loads, and the folder's README isn't a change.
        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);

        _repo.Write(".keybump/config.json", """{ "watch": ["lib/**"] }""");
        var second = await _repo.RunAsync("init", "--no-tool");
        Assert.Contains("kept     .keybump/config.json", second.Output, StringComparison.Ordinal);
        Assert.Equal("""{ "watch": ["lib/**"] }""", _repo.Read(".keybump/config.json"));

        var forced = await _repo.RunAsync("init", "--no-tool", "--force");
        Assert.Contains("wrote    .keybump/config.json", forced.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_existing_publish_workflow_is_kept_and_its_name_matters()
    {
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n");

        var result = await _repo.RunAsync("init", "--no-tool");

        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.Contains("Trusted Publishing is bound to", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_says_what_the_changelog_needs()
    {
        _repo.Write("CHANGELOG.md", "# Changelog\n\n## [Unreleased]\n\n## [1.0.0-rc.1]\n\nRC.\n");

        var result = await _repo.RunAsync("init", "--no-tool");

        Assert.Contains("has an Unreleased section", result.Output, StringComparison.Ordinal);
        Assert.Contains("newest release KeyBump reads is 1.0.0-rc.1", result.Output, StringComparison.Ordinal);
        Assert.Contains("Tag it v1.0.0-rc.1", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_local_build_skips_the_manifest_and_points_the_actions_at_main()
    {
        var result = await _repo.RunAsync("init");

        Assert.Contains("skipped  the tool manifest", result.Output, StringComparison.Ordinal);
        Assert.Contains("actions/plan@main", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
        Assert.Contains("pin them to a release tag", result.Output, StringComparison.Ordinal);
    }
}
