using System.Text.RegularExpressions;

namespace KeyBump.Tests;

/// <summary>
/// init through the CLI wherever the build doesn't matter. Pinning depends on whether this build is a release, so the
/// pin policy is driven with a stated identity; CI runs the real release-marked package through init end to end.
/// </summary>
public sealed partial class InitTests : IDisposable
{
    private static readonly ToolIdentity Released = new(Release: "9.9.9");
    private readonly TempRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private Task<(int ExitCode, string Output, string Error)> InitAsync(params string[] args) => _repo.RunAsync(["init", "--no-tool", .. args]);

    private async Task PinAsync(bool force = false)
    {
        using var output = new StringWriter();
        await Init.RunAsync(_repo.Root, force, tool: true, branch: null, Released, output);
        _pinned = output.ToString();
    }

    private string _pinned = "";

    // An offline feed, so a pin that has to install fails at once instead of reaching nuget.org.
    private static void Offline(string root) => File.WriteAllText(Path.Combine(root, "nuget.config"), $"""
        <configuration><packageSources><clear /><add key="offline" value="{Directory.CreateDirectory(Path.Combine(root, "feed")).FullName}" /></packageSources></configuration>
        """);

    private void Manifest(string entry) =>
        _repo.Write("dotnet-tools.json", $$"""{ "version": 1, "isRoot": true, "tools": { {{entry}} } }""");

    [Fact]
    public async Task Init_sets_a_repository_up_and_a_second_run_keeps_it()
    {
        var first = await InitAsync();

        Assert.Equal(0, first.ExitCode);
        foreach (var path in new[] { ".keybump/config.json", ".keybump/README.md", ".github/workflows/keybump.yml", ".github/workflows/publish.yml" })
        {
            Assert.Contains($"wrote    {path}", first.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("\r", _repo.Read(path), StringComparison.Ordinal);
        }

        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);

        _repo.Write(".keybump/config.json", """{ "watch": ["lib/**"] }""");
        Assert.Contains("kept     .keybump/config.json (--force rewrites it)", (await InitAsync()).Output, StringComparison.Ordinal);
        Assert.Equal("""{ "watch": ["lib/**"] }""", _repo.Read(".keybump/config.json"));

        await InitAsync("--force");
        Assert.Contains("\"sections\"", _repo.Read(".keybump/config.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_publish_workflow_names_its_branch_its_solution_and_one_action_ref()
    {
        _repo.Git("checkout", "-q", "-b", "develop");
        _repo.Write(".keybump/config.json", """{ "solution": "src/Acme.slnx", "sections": ["Docs"] }""");

        await InitAsync("--force");
        var publish = _repo.Read(".github/workflows/publish.yml");

        Assert.Contains("    branches: [develop]\n", publish, StringComparison.Ordinal);
        var refs = Regex.Matches(publish, @"uses: rkingon/dotnet-keybump/actions/(?:plan|release-pr|publish)@(\S+)\n").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Single(refs);
        Assert.Contains("dotnet build \"src/Acme.slnx\" -c Release -p:Version=\"$VERSION\"\n", publish, StringComparison.Ordinal);
        Assert.Contains("dotnet pack \"src/Acme.slnx\" -c Release --no-build", publish, StringComparison.Ordinal);
        Assert.Equal(["plan", "publish"], FullHistoryJobs(publish));

        await InitAsync("--force", "--branch", "trunk");
        Assert.Contains("    branches: [trunk]\n", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_branch_or_solution_a_workflow_cant_name_plainly_is_refused_before_anything_is_written()
    {
        var branch = await InitAsync("--branch", "release,stable");
        Assert.Equal(2, branch.ExitCode);
        Assert.Contains("can't be written into a workflow trigger", branch.Error, StringComparison.Ordinal);
        Assert.False(_repo.Exists(".keybump/config.json"));

        _repo.Write(".keybump/config.json", """{ "solution": "A $(x).slnx" }""");
        Assert.Equal(2, (await InitAsync()).ExitCode);
        Assert.False(_repo.Exists(".github/workflows/publish.yml"));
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
        await InitAsync();
        Assert.Equal(3, Regex.Count(_repo.Read(".github/workflows/publish.yml"), "dotnet-version: 10.0.x"));

        _repo.Write("global.json", """{ "sdk": { "version": "10.0.100" } }""");
        await InitAsync("--force");
        Assert.Contains("global-json-file: global.json", _repo.Read(".github/workflows/keybump.yml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_says_what_keybump_says_of_the_repository()
    {
        _repo.Write(".keybump/config.json", """{ "sections": ["Docs"] }""").Write(".keybump/x.md", "## Nope\n- a\n");
        var broken = await InitAsync();
        Assert.Contains("keybump check: keybump: .keybump/x.md:1: \"Nope\" isn't a section", broken.Output, StringComparison.Ordinal);
        Assert.Contains("First release: dotnet keybump add --bump minor", broken.Output, StringComparison.Ordinal);
        File.Delete(_repo.Path(".keybump/x.md"));

        _repo.Write("CHANGELOG.md", "# Changelog\n\n## [Unreleased]\n\n## 1.0.0 (2026-01-01)\n\nFirst.\n").Commit();
        var untagged = await InitAsync();
        Assert.Contains("has an Unreleased section", untagged.Output, StringComparison.Ordinal);
        Assert.Contains("The next run on main publishes 1.0.0 (keybump unpublished)", untagged.Output, StringComparison.Ordinal);

        _repo.Write("CHANGELOG.md", "# Changelog\n\n## 1.0.0 (2026-01-01)\n\nFirst.\n").Commit();
        _repo.Git("tag", "v1.0.0");
        Assert.Contains("Every release in the changelog is tagged", (await InitAsync()).Output, StringComparison.Ordinal);

        _repo.Write("CHANGELOG.md", $"# Changelog\n\n## 1.1.0 (2026-01-02)\n\n{(global::KeyBump.Changelog.Draft)}\n\n## 1.0.0 (2026-01-01)\n\nFirst.\n").Commit();
        var draft = await InitAsync();
        Assert.Contains("keybump unpublished: keybump: 1.1.0 was merged as a draft", draft.Output, StringComparison.Ordinal);
        Assert.Contains("keybump check: keybump: CHANGELOG.md: a release's opening paragraph is still", draft.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_publish_workflow_is_left_alone_and_said_to_be()
    {
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n");

        var result = await InitAsync();

        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.Contains("publish.yml was kept as it was", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Package_advice_only_where_packages_have_sections_and_a_broken_solution_is_said()
    {
        _repo.Write("Acme.slnx", "<Solution><Project");
        var broken = await InitAsync();
        Assert.Contains("Acme.slnx isn't valid XML", broken.Output, StringComparison.Ordinal);
        Assert.Contains("nuget.org: a Trusted Publishing policy", broken.Output, StringComparison.Ordinal);

        _repo.Write(".keybump/config.json", """{ "sections": ["Docs"] }""");
        Assert.DoesNotContain("Acme.slnx", (await InitAsync()).Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Init_repairs_a_broken_config_and_refuses_stray_arguments()
    {
        _repo.Write(".keybump/config.json", "{ not json");
        Assert.Equal(0, (await InitAsync()).ExitCode);
        Assert.Equal(0, (await InitAsync("--force")).ExitCode);
        Assert.Equal(0, (await _repo.RunAsync("check")).ExitCode);

        Assert.Equal(2, (await InitAsync("elsewhere")).ExitCode);
    }

    [Fact]
    public async Task A_matching_pin_is_kept_and_another_is_kept_unless_forced()
    {
        Offline(_repo.Root);
        Manifest("""  "keybump": { "version": "9.9.9", "commands": ["keybump"] }""");
        await PinAsync();
        Assert.Contains("kept     KeyBump 9.9.9 in dotnet-tools.json\n", _pinned, StringComparison.Ordinal);

        Manifest("""  "keybump": { "version": "0.2.0", "commands": ["keybump"] }""");
        await PinAsync();
        Assert.Contains("kept     KeyBump 0.2.0 in dotnet-tools.json (this is 9.9.9: --force pins it)", _pinned, StringComparison.Ordinal);

        // Forced, it updates the pin: offline that fails, and nothing is rewritten.
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n");
        await Assert.ThrowsAsync<KeyBumpException>(() => PinAsync(force: true));
        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.Contains("\"0.2.0\"", _repo.Read("dotnet-tools.json"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""  "keybump": { "version": "0.*", "commands": ["keybump"] }""", "can't restore")]
    [InlineData("""  "keybump": { "version": "0.4.0", "commands": [] }""", "can't restore")]
    [InlineData("""  "keybump": "0.4.0" """, "can't restore")]
    [InlineData("""  "keybump": { "version": "0.4.0", "commands": ["keybump"] }, "KeyBump": { "version": "0.3.0", "commands": ["keybump"] }""", "pins KeyBump 2 times")]
    public async Task A_pin_dotnet_couldnt_restore_is_refused(string entry, string message)
    {
        Manifest(entry);

        var error = await Assert.ThrowsAsync<KeyBumpException>(() => PinAsync());

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.False(_repo.Exists(".keybump/config.json"));
    }

    [Fact]
    public async Task A_pin_that_fails_writes_nothing_and_leaves_no_manifest()
    {
        Offline(_repo.Root);

        await Assert.ThrowsAsync<KeyBumpException>(() => PinAsync());

        Assert.False(_repo.Exists("dotnet-tools.json"));
        Assert.False(_repo.Exists(".keybump/config.json"));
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

            await Assert.ThrowsAsync<KeyBumpException>(() => Init.RunAsync(nested, force: false, tool: true, branch: null, Released, output));
            Assert.False(File.Exists(Path.Combine(nested, "dotnet-tools.json")));
            Assert.Equal(manifest, File.ReadAllText(Path.Combine(parent, "dotnet-tools.json")));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void The_readme_shows_the_workflows_init_writes()
    {
        var readme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../README.md"));
        var actionRef = ActionRef().Match(readme).Groups[1].Value;

        Assert.Equal(Init.PublishWorkflow(actionRef, Init.Sdk.GlobalJson, "main", solution: null), Block(readme, "# .github/workflows/publish.yml"));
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
