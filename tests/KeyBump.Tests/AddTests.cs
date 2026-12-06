namespace KeyBump.Tests;

public sealed class AddTests : IDisposable
{
    private readonly TempRepo _repo = new();

    public AddTests() => _repo.Write(".keybump/config.json", """{ "packages": ["Acme"] }""").Commit();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task A_change_is_named_for_its_branch_and_never_overwritten()
    {
        _repo.Git("checkout", "-q", "-b", "feature/Shared-Fixtures");

        var first = await _repo.RunAsync("add");
        var second = await _repo.RunAsync("add");

        Assert.Equal(".keybump/feature-shared-fixtures.md", first.Output.Trim());
        Assert.Equal(".keybump/feature-shared-fixtures-2.md", second.Output.Trim());
    }

    [Fact]
    public async Task On_main_a_change_is_named_for_when()
    {
        var result = await _repo.RunAsync("add");
        Assert.StartsWith(".keybump/change-", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("readme")]
    [InlineData("config")]
    [InlineData("../escape")]
    [InlineData("Upper")]
    public async Task Names_that_arent_a_change_are_refused(string slug)
    {
        var result = await _repo.RunAsync("add", slug);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public async Task The_template_fails_check_until_its_written()
    {
        await _repo.RunAsync("add", "x");
        Assert.Equal(1, (await _repo.RunAsync("check")).ExitCode);

        File.AppendAllText(_repo.Path(".keybump/x.md"), "## Acme\n- done\n");
        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);
    }

    [Fact]
    public async Task Paths_resolve_from_the_root_in_a_subdirectory()
    {
        Directory.CreateDirectory(_repo.Path("src/deep"));

        var result = await TempRepo.RunInAsync(_repo.Path("src/deep"), "add", "x");

        Assert.Equal(0, result.ExitCode);
        Assert.True(_repo.Exists(".keybump/x.md"));
    }

    [Fact]
    public async Task Unknown_config_keys_are_refused()
    {
        _repo.Write(".keybump/config.json", """{ "sectons": [] }""");
        var result = await _repo.RunAsync("check");
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("unknown key \"sectons\"", result.Error, StringComparison.Ordinal);
    }
}
