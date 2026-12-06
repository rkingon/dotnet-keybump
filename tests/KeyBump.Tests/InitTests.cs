using System.Text.RegularExpressions;

namespace KeyBump.Tests;

public sealed partial class InitTests : IDisposable
{
    private static readonly ToolIdentity Local = new(Release: null);
    private static readonly ToolIdentity Released = new(Release: "9.9.9");
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private async Task<(int ExitCode, string Output)> InitAsync(ToolIdentity identity, bool force = false, bool tool = true)
    {
        using var output = new StringWriter();
        var exitCode = await Init.RunAsync(_repo.Root, force, tool, identity, output);
        return (exitCode, output.ToString());
    }

    // An offline feed, so a pin that has to install fails at once instead of reaching nuget.org.
    private void Offline() => _repo.Write("nuget.config", $"""
        <configuration>
          <packageSources>
            <clear />
            <add key="offline" value="{Directory.CreateDirectory(_repo.Path("feed")).FullName}" />
          </packageSources>
        </configuration>
        """);

    [Fact]
    public async Task Init_sets_a_repository_up_and_a_second_run_keeps_it()
    {
        var first = await _repo.RunAsync("init", "--no-tool");

        Assert.Equal(0, first.ExitCode);
        foreach (var path in new[] { ".keybump/config.json", ".keybump/README.md", ".github/workflows/keybump.yml", ".github/workflows/publish.yml" })
        {
            Assert.Contains($"wrote    {path}", first.Output, StringComparison.Ordinal);
        }

        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);

        _repo.Write(".keybump/config.json", """{ "watch": ["lib/**"] }""");
        var second = await _repo.RunAsync("init", "--no-tool");
        Assert.Contains("kept     .keybump/config.json", second.Output, StringComparison.Ordinal);
        Assert.Equal("""{ "watch": ["lib/**"] }""", _repo.Read(".keybump/config.json"));

        await _repo.RunAsync("init", "--no-tool", "--force");
        Assert.Contains("\"sections\"", _repo.Read(".keybump/config.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_workflows_are_pinned_to_a_release_and_point_at_main_from_a_local_build()
    {
        await InitAsync(Released, tool: false);
        Assert.Equal(Init.PublishWorkflow("v9.9.9", Init.Sdk.Latest), _repo.Read(".github/workflows/publish.yml"));

        var local = await InitAsync(Local, force: true);
        Assert.Equal(Init.PublishWorkflow("main", Init.Sdk.Latest), _repo.Read(".github/workflows/publish.yml"));
        Assert.Contains("skipped  the tool manifest", local.Output, StringComparison.Ordinal);
        Assert.Contains("pin them to a release tag", local.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sdk_comes_from_global_json_only_when_there_is_one()
    {
        await InitAsync(Local);
        Assert.Contains("dotnet-version: 10.0.x", _repo.Read(".github/workflows/keybump.yml"), StringComparison.Ordinal);
        Assert.DoesNotContain("global.json", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);

        _repo.Write("global.json", """{ "sdk": { "version": "10.0.100" } }""");
        await InitAsync(Local, force: true);
        Assert.Contains("global-json-file: global.json", _repo.Read(".github/workflows/keybump.yml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_matching_pin_is_kept_and_another_is_kept_unless_forced()
    {
        Offline();
        _repo.Write("dotnet-tools.json", """{ "version": 1, "isRoot": true, "tools": { "keybump": { "version": "9.9.9", "commands": ["keybump"] } } }""");
        Assert.Contains("kept     KeyBump 9.9.9 in dotnet-tools.json", (await InitAsync(Released)).Output, StringComparison.Ordinal);

        _repo.Write("dotnet-tools.json", """{ "version": 1, "isRoot": true, "tools": { "keybump": { "version": "0.2.0", "commands": ["keybump"] } } }""");
        Assert.Contains("kept     KeyBump 0.2.0 in dotnet-tools.json (the workflows' actions are at v9.9.9", (await InitAsync(Released)).Output, StringComparison.Ordinal);

        // Forced, it updates the pin: offline that fails, and nothing is rewritten.
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n");
        await Assert.ThrowsAsync<KeyBumpException>(() => InitAsync(Released, force: true));
        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.Contains("0.2.0", _repo.Read("dotnet-tools.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pin_that_fails_writes_nothing_and_leaves_no_manifest()
    {
        Offline();

        await Assert.ThrowsAsync<KeyBumpException>(() => InitAsync(Released));

        Assert.False(_repo.Exists("dotnet-tools.json"));
        Assert.False(_repo.Exists(".keybump/config.json"));
        Assert.False(_repo.Exists(".github/workflows/publish.yml"));
    }

    [Fact]
    public async Task A_manifest_above_the_repository_isnt_its_pin()
    {
        var parent = Directory.CreateTempSubdirectory("keybump-parent-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(parent, "dotnet-tools.json"), """{ "version": 1, "isRoot": true, "tools": { "keybump": { "version": "9.9.9", "commands": ["keybump"] } } }""");
            var nested = Path.Combine(parent, "repo");
            Directory.CreateDirectory(nested);
            _repo.Git("init", "-q", nested);
            using var output = new StringWriter();
            File.WriteAllText(Path.Combine(nested, "nuget.config"), $"""<configuration><packageSources><clear /><add key="offline" value="{Directory.CreateDirectory(Path.Combine(parent, "feed")).FullName}" /></packageSources></configuration>""");

            // Not "kept": the parent's pin isn't the repository's, so it tries to pin, and offline that fails.
            await Assert.ThrowsAsync<KeyBumpException>(() => Init.RunAsync(nested, force: false, tool: true, Released, output));
            Assert.False(File.Exists(Path.Combine(nested, "dotnet-tools.json")));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task Init_repairs_a_broken_config_and_refuses_stray_arguments()
    {
        _repo.Write(".keybump/config.json", "{ not json");
        Assert.Contains("init --force writes the defaults", (await _repo.RunAsync("init", "--no-tool")).Output, StringComparison.Ordinal);

        Assert.Equal(0, (await _repo.RunAsync("init", "--no-tool", "--force")).ExitCode);
        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);

        Assert.Equal(2, (await _repo.RunAsync("init", "elsewhere", "--no-tool")).ExitCode);
    }

    [Fact]
    public async Task An_existing_publish_workflow_is_kept_and_its_name_matters()
    {
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n");
        var mine = await InitAsync(Local);
        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.Contains("Trusted Publishing is bound to", mine.Output, StringComparison.Ordinal);

        await InitAsync(Local, force: true);
        Assert.DoesNotContain("Trusted Publishing is bound to", (await InitAsync(Local)).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_says_what_the_changelog_needs_and_whether_its_release_is_tagged()
    {
        _repo.Write("CHANGELOG.md", "# Changelog\n\n## [Unreleased]\n\n## [1.0.0-rc.1]\n\nRC.\n").Commit();

        var untagged = await InitAsync(Local);
        Assert.Contains("has an Unreleased section", untagged.Output, StringComparison.Ordinal);
        Assert.Contains("v1.0.0-rc.1 isn't tagged", untagged.Output, StringComparison.Ordinal);

        _repo.Git("tag", "v1.0.0-rc.1");
        Assert.Contains("tagged v1.0.0-rc.1", (await InitAsync(Local)).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Package_advice_only_where_packages_have_sections()
    {
        Assert.Contains("No *.slnx or *.sln", (await InitAsync(Local)).Output, StringComparison.Ordinal);

        _repo.Write(".keybump/config.json", """{ "sections": ["Docs"] }""");
        Assert.DoesNotContain("No *.slnx or *.sln", (await InitAsync(Local)).Output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_readme_shows_the_workflows_init_writes()
    {
        var readme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../README.md"));
        var actionRef = ActionRef().Match(readme).Groups[1].Value;

        Assert.Equal(Init.PublishWorkflow(actionRef, Init.Sdk.GlobalJson), Block(readme, "# .github/workflows/publish.yml"));
        Assert.Equal(Init.CheckWorkflow(Init.Sdk.GlobalJson), Block(readme, "# .github/workflows/keybump.yml"));
    }

    private static string Block(string readme, string first)
    {
        var start = readme.IndexOf($"```yaml\n{first}\n", StringComparison.Ordinal) + $"```yaml\n{first}\n".Length;
        return readme[start..readme.IndexOf("```\n", start, StringComparison.Ordinal)];
    }

    [GeneratedRegex(@"dotnet-keybump/actions/plan@(\S+)")]
    private static partial Regex ActionRef();
}
