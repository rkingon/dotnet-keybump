using System.Text.RegularExpressions;

namespace KeyBump.Tests;

public sealed partial class InitTests : IDisposable
{
    private static readonly ToolIdentity Local = new(Release: null);
    private static readonly ToolIdentity Released = new(Release: "9.9.9");
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private async Task<string> InitAsync(ToolIdentity identity, bool force = false, bool tool = false)
    {
        using var output = new StringWriter();
        Assert.Equal(0, await Init.RunAsync(_repo.Root, force, tool, identity, output));
        return output.ToString();
    }

    // An offline feed, so a pin that has to install fails at once instead of reaching nuget.org.
    private void Offline(string root) => File.WriteAllText(Path.Combine(root, "nuget.config"), $"""
        <configuration><packageSources><clear /><add key="offline" value="{Directory.CreateDirectory(Path.Combine(root, "feed")).FullName}" /></packageSources></configuration>
        """);

    private void Pin(string version) =>
        _repo.Write("dotnet-tools.json", $$"""{ "version": 1, "isRoot": true, "tools": { "keybump": { "version": "{{version}}", "commands": ["keybump"] } } }""");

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
        Assert.Contains("kept     .keybump/config.json (--force rewrites it)", second.Output, StringComparison.Ordinal);
        Assert.Equal("""{ "watch": ["lib/**"] }""", _repo.Read(".keybump/config.json"));

        await _repo.RunAsync("init", "--no-tool", "--force");
        Assert.Contains("\"sections\"", _repo.Read(".keybump/config.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_publish_workflow_names_the_release_its_trigger_and_what_needs_history()
    {
        _repo.Git("checkout", "-q", "-b", "develop");

        await InitAsync(Released);
        var publish = _repo.Read(".github/workflows/publish.yml");

        Assert.Contains("    branches: [develop]\n", publish, StringComparison.Ordinal);
        Assert.Equal(3, Regex.Count(publish, @"uses: rkingon/dotnet-keybump/actions/\S+@v9\.9\.9\n"));
        Assert.DoesNotContain("@main", publish, StringComparison.Ordinal);
        Assert.Equal(["plan", "publish"], FullHistoryJobs(publish));

        await InitAsync(Local, force: true);
        Assert.Equal(3, Regex.Count(_repo.Read(".github/workflows/publish.yml"), @"uses: rkingon/dotnet-keybump/actions/\S+@main\n"));
    }

    [Fact]
    public void Keybumps_own_publish_workflow_checks_out_history_where_it_reads_it()
    {
        var own = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../.github/workflows/publish.yml"));
        Assert.Equal(["plan", "publish"], FullHistoryJobs(own));
    }

    [Fact]
    public async Task The_sdk_comes_from_global_json_only_when_there_is_one()
    {
        await InitAsync(Local);
        Assert.Equal(3, Regex.Count(_repo.Read(".github/workflows/publish.yml"), "dotnet-version: 10.0.x"));
        Assert.DoesNotContain("global.json", _repo.Read(".github/workflows/keybump.yml"), StringComparison.Ordinal);

        _repo.Write("global.json", """{ "sdk": { "version": "10.0.100" } }""");
        await InitAsync(Local, force: true);
        Assert.Contains("global-json-file: global.json", _repo.Read(".github/workflows/keybump.yml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_matching_pin_is_kept_and_another_is_kept_unless_forced()
    {
        Offline(_repo.Root);
        Pin("9.9.9");
        Assert.Contains("kept     KeyBump 9.9.9 in dotnet-tools.json\n", await InitAsync(Released, tool: true), StringComparison.Ordinal);

        Pin("0.2.0");
        Assert.Contains("kept     KeyBump 0.2.0 in dotnet-tools.json (this is 9.9.9: --force pins it)", await InitAsync(Released, tool: true), StringComparison.Ordinal);

        // Forced, it updates the pin: offline that fails, and nothing is rewritten.
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n");
        await Assert.ThrowsAsync<KeyBumpException>(() => InitAsync(Released, force: true, tool: true));
        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.Contains("\"0.2.0\"", _repo.Read("dotnet-tools.json"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "version": 1, "tools": { "keybump": { "version": "0.*" } } }""", "isn't one exact version")]
    [InlineData("""{ "version": 1, "tools": [] }""", "needs a \"tools\" object")]
    [InlineData("""{ "version": 1, "tools": { "keybump": "0.4.0" } }""", "isn't one exact version")]
    [InlineData("{ not json", "isn't valid JSON")]
    public async Task A_manifest_that_pins_no_exact_version_is_refused(string manifest, string message)
    {
        _repo.Write("dotnet-tools.json", manifest);

        var error = await Assert.ThrowsAsync<KeyBumpException>(() => InitAsync(Released, tool: true));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.False(_repo.Exists(".keybump/config.json"));
    }

    [Fact]
    public async Task A_pin_that_fails_writes_nothing_and_leaves_no_manifest()
    {
        Offline(_repo.Root);

        await Assert.ThrowsAsync<KeyBumpException>(() => InitAsync(Released, tool: true));

        Assert.False(_repo.Exists("dotnet-tools.json"));
        Assert.False(_repo.Exists(".keybump/config.json"));
        Assert.False(_repo.Exists(".github/workflows/publish.yml"));
    }

    [Fact]
    public async Task A_manifest_above_the_repository_is_neither_read_nor_written()
    {
        var parent = Directory.CreateTempSubdirectory("keybump-parent-").FullName;
        try
        {
            var manifest = """{ "version": 1, "isRoot": true, "tools": { "keybump": { "version": "9.9.9", "commands": ["keybump"] } } }""";
            File.WriteAllText(Path.Combine(parent, "dotnet-tools.json"), manifest);
            var nested = Directory.CreateDirectory(Path.Combine(parent, "repo")).FullName;
            _repo.Git("init", "-q", nested);
            Offline(nested);
            using var output = new StringWriter();

            // Not "kept": the parent's pin isn't the repository's, so it tries to pin its own, and offline that fails.
            await Assert.ThrowsAsync<KeyBumpException>(() => Init.RunAsync(nested, force: false, tool: true, Released, output));
            Assert.False(File.Exists(Path.Combine(nested, "dotnet-tools.json")));
            Assert.Equal(manifest, File.ReadAllText(Path.Combine(parent, "dotnet-tools.json")));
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
    public async Task A_kept_publish_workflow_is_reported_as_it_is()
    {
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n# see rkingon/dotnet-keybump/actions/publish@v1\n");
        Assert.Contains("move its packing into the KeyBump actions", await InitAsync(Released), StringComparison.Ordinal);
        Assert.Equal("name: Mine\n# see rkingon/dotnet-keybump/actions/publish@v1\n", _repo.Read(".github/workflows/publish.yml"));

        _repo.Write(".github/workflows/publish.yml", "jobs:\n  publish:\n    steps:\n      - uses: rkingon/dotnet-keybump/actions/publish@v0.3.0\n");
        Assert.Contains("publish.yml is kept, on the actions at v0.3.0; this KeyBump writes v9.9.9", await InitAsync(Released), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_says_what_the_newest_release_needs()
    {
        _repo.Write("CHANGELOG.md", "# Changelog\n\n## [Unreleased]\n\n## [1.0.0-rc.1]\n\nRC.\n").Commit();
        var untagged = await InitAsync(Local);
        Assert.Contains("has an Unreleased section", untagged, StringComparison.Ordinal);
        Assert.Contains("1.0.0-rc.1, has no v1.0.0-rc.1 tag: if it's already published, tag its commit; otherwise the next run on main publishes it", untagged, StringComparison.Ordinal);

        _repo.Git("tag", "v1.0.0-rc.1");
        Assert.Contains("1.0.0-rc.1, tagged v1.0.0-rc.1", await InitAsync(Local), StringComparison.Ordinal);

        _repo.Write("CHANGELOG.md", $"# Changelog\n\n## 1.0.0 (2026-01-01)\n\n{(global::KeyBump.Changelog.Draft)}\n\n## [1.0.0-rc.1]\n\nRC.\n");
        Assert.Contains("1.0.0, is a draft: write its opening paragraph", await InitAsync(Local), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Package_advice_only_where_packages_have_sections_and_a_broken_solution_is_said()
    {
        Assert.Contains("No *.slnx or *.sln", await InitAsync(Local), StringComparison.Ordinal);

        _repo.Write("Acme.slnx", "<Solution><Project");
        var broken = await InitAsync(Local);
        Assert.Contains("Acme.slnx isn't valid XML", broken, StringComparison.Ordinal);
        Assert.Contains("nuget.org: a Trusted Publishing policy", broken, StringComparison.Ordinal);

        _repo.Write(".keybump/config.json", """{ "sections": ["Docs"] }""");
        Assert.DoesNotContain("Acme.slnx", await InitAsync(Local), StringComparison.Ordinal);
    }

    [Fact]
    public void The_readme_shows_the_workflows_init_writes()
    {
        var readme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../README.md"));
        var actionRef = ActionRef().Match(readme).Groups[1].Value;

        Assert.Equal(Init.PublishWorkflow(actionRef, Init.Sdk.GlobalJson, "main"), Block(readme, "# .github/workflows/publish.yml"));
        Assert.Equal(Init.CheckWorkflow(Init.Sdk.GlobalJson), Block(readme, "# .github/workflows/keybump.yml"));
    }

    /// <summary>The jobs whose checkout asks for all of history.</summary>
    private static string[] FullHistoryJobs(string workflow) =>
        [.. JobBlock().Matches(workflow).Where(m => m.Groups[2].Value.Contains("fetch-depth: 0", StringComparison.Ordinal)).Select(m => m.Groups[1].Value)];

    private static string Block(string readme, string first)
    {
        var start = readme.IndexOf($"```yaml\n{first}\n", StringComparison.Ordinal) + $"```yaml\n{first}\n".Length;
        return readme[start..readme.IndexOf("```\n", start, StringComparison.Ordinal)];
    }

    [GeneratedRegex(@"dotnet-keybump/actions/plan@(\S+)")]
    private static partial Regex ActionRef();

    [GeneratedRegex(@"^  ([a-z-]+):\n((?:(?:    .*)?\n)+)", RegexOptions.Multiline)]
    private static partial Regex JobBlock();
}
