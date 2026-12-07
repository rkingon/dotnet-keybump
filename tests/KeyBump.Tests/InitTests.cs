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

        // A solution's name is written as JSON, whatever it holds.
        _repo.Write(".keybump/config.json", """{ "solution": "Acme \"Suite\".slnx" }""");
        await InitAsync("--force");
        Assert.Equal("Acme \"Suite\".slnx", global::KeyBump.Config.Load(_repo.Root).Solution);
    }

    [Fact]
    public async Task One_workflow_serves_any_test_runner_and_global_json_is_read_as_the_sdk_reads_it()
    {
        // The runner is the release's own (publish passes it as $TEST_RUNNER), so the workflow doesn't depend on it.
        _repo.Write("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");
        await InitAsync();
        var mtp = _repo.Read(".github/workflows/publish.yml");
        _repo.Write("global.json", "null");
        Assert.Equal(0, (await InitAsync("--force")).ExitCode);
        Assert.Equal(mtp, _repo.Read(".github/workflows/publish.yml"));

        // setup-dotnet reads global.json for its SDK only when it pins one.
        Assert.Contains("dotnet-version: 10.0.x", mtp, StringComparison.Ordinal);
        _repo.Write("global.json", """{ "sdk": { "version": "10.0.100" } }""");
        await InitAsync("--force");
        Assert.Contains("global-json-file: global.json", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_publish_workflow_names_its_branch_its_solution_and_one_action_ref()
    {
        _repo.Git("checkout", "-q", "-b", "develop");
        _repo.Write(".keybump/config.json", """{ "solution": "src/Acme.slnx", "sections": ["Docs"] }""");

        await InitAsync("--force");
        var publish = _repo.Read(".github/workflows/publish.yml");

        Assert.Contains("    branches: ['develop']\n", publish, StringComparison.Ordinal);
        var refs = Regex.Matches(publish, @"uses: rkingon/dotnet-keybump/actions/(?:plan|release-pr|publish)@(\S+)\n").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Single(refs);
        Assert.Contains("dotnet build ${SOLUTION:+\"$SOLUTION\"} -c Release -p:Version=\"$VERSION\"\n", publish, StringComparison.Ordinal);
        Assert.DoesNotContain("src/Acme.slnx", publish, StringComparison.Ordinal);
        Assert.Equal(["plan", "publish"], FullHistoryJobs(publish));

        await InitAsync("--force", "--branch", "trunk");
        Assert.Contains("    branches: ['trunk']\n", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);

        // Forced, the config is rewritten with the solution the workflow packs, so discovery still finds it.
        Assert.Contains("\"solution\": \"src/Acme.slnx\"", _repo.Read(".keybump/config.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_branch_a_workflow_cant_name_plainly_is_refused_before_anything_is_written()
    {
        foreach (var name in new[] { "release,stable", "bad..name", "keybump/release", "keybump", "keybump/release/stable" })
        {
            var branch = await InitAsync("--branch", name);
            Assert.Equal(2, branch.ExitCode);
            Assert.Contains("can't be written into a workflow trigger", branch.Error, StringComparison.Ordinal);
            Assert.False(_repo.Exists(".keybump/config.json"));
        }

        // A solution's name is never written into the workflow (the pack reads $SOLUTION), so any name serves.
        _repo.Write(".keybump/config.json", """{ "solution": "A $(x).slnx", "sections": ["Docs"] }""");
        Assert.Equal(0, (await InitAsync()).ExitCode);
        Assert.DoesNotContain("A $(x)", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keybumps_own_publish_workflow_gates_its_jobs_as_the_one_init_writes()
    {
        var own = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../.github/workflows/publish.yml")).ReplaceLineEndings("\n");
        await InitAsync();
        var written = _repo.Read(".github/workflows/publish.yml");

        Assert.Equal(["plan", "publish"], FullHistoryJobs(own));
        Assert.Equal(Gates(written), Gates(own));
        Assert.Equal([("plan", null, null), ("release-pr", null, null), ("publish", "plan", "fromJSON(needs.plan.outputs.releases || '[]')[0] != null")], Gates(written));
    }

    [Fact]
    public async Task The_default_branch_comes_from_origin_even_when_it_isnt_cached()
    {
        var origin = Directory.CreateTempSubdirectory("keybump-origin-").FullName;
        try
        {
            _repo.Write("a.txt", "a").Commit();
            _repo.Git("init", "-q", "--bare", "-b", "main", origin);
            _repo.Git("remote", "add", "origin", origin);
            _repo.Git("push", "-q", "origin", "main");
            _repo.Git("checkout", "-q", "-b", "topic");

            var result = await InitAsync();

            Assert.Contains("    branches: ['main']\n", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
            Assert.Contains("publishing on main, from origin's default", result.Output, StringComparison.Ordinal);

            // origin's default moves; this clone's cached origin/HEAD still says main: origin is asked first.
            _repo.Git("remote", "set-head", "origin", "main");
            _repo.Git("push", "-q", "origin", "main:trunk");
            _repo.Git("--git-dir", origin, "symbolic-ref", "HEAD", "refs/heads/trunk");
            await InitAsync("--force");
            Assert.Contains("    branches: ['trunk']\n", _repo.Read(".github/workflows/publish.yml"), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(origin, recursive: true);
        }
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
    public async Task Init_repeats_what_check_and_unpublished_say_of_what_is_committed()
    {
        _repo.Write(".keybump/config.json", """{ "sections": ["Docs"] }""").Write(".keybump/x.md", "## Nope\n- a\n");
        var broken = await InitAsync();
        Assert.Contains("keybump check:\n      keybump: .keybump/x.md:1: \"Nope\" isn't a section", broken.Output, StringComparison.Ordinal);
        Assert.Contains("keybump unpublished:\n      (nothing)", broken.Output, StringComparison.Ordinal);
        Assert.Contains("First release: dotnet keybump add --bump minor", broken.Output, StringComparison.Ordinal);
        File.Delete(_repo.Path(".keybump/x.md"));

        _repo.Write("CHANGELOG.md", "# Changelog\n\n## [Unreleased]\n\n## 1.0.0 (2026-01-01)\n\nFirst.\n").Commit();
        var first = _repo.Git("rev-parse", "HEAD").Trim();
        _repo.Write("CHANGELOG.md", "# Changelog\n\n## 1.1.0 (2026-01-02)\n\nSecond.\n\n## 1.0.0 (2026-01-01)\n\nFirst.\n").Commit();
        var second = _repo.Git("rev-parse", "HEAD").Trim();

        // Deleted in the working tree, the changelog still has its committed releases: no first-release advice.
        File.Delete(_repo.Path("CHANGELOG.md"));
        var listed = await InitAsync();
        Assert.Contains($"keybump unpublished:\n      1.1.0 {second}\n", listed.Output, StringComparison.Ordinal);
        Assert.Contains("keybump check:\n      keybump: 0 changes ok.", listed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("First release", listed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(first, listed.Output, StringComparison.Ordinal);
        _repo.Git("checkout", "-q", "--", "CHANGELOG.md");

        _repo.Write("CHANGELOG.md", $"# Changelog\n\n## 1.2.0 (2026-01-03)\n\n{(global::KeyBump.Changelog.Draft)}\n\n## 1.1.0 (2026-01-02)\n\nSecond.\n").Commit();
        var draft = await InitAsync();
        Assert.Contains("keybump unpublished:\n      keybump: 1.2.0 was merged as a draft", draft.Output, StringComparison.Ordinal);
        Assert.Contains("keybump check:\n      keybump: CHANGELOG.md: a release's opening paragraph is still", draft.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_workflow_that_will_be_kept_isnt_held_to_what_init_would_write()
    {
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n").Write(".keybump/config.json", """{ "solution": "Acme Suite.slnx", "sections": ["Docs"] }""");

        var result = await InitAsync("--branch", "release,stable");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.True(_repo.Exists(".github/workflows/keybump.yml"));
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
    public async Task A_broken_solution_is_said_and_the_checklist_still_ends_it()
    {
        _repo.Write("Acme.slnx", "<Solution><Project").Write(".keybump/x.md", "## Docs\n- a\n");

        var broken = await InitAsync();

        Assert.Contains("Acme.slnx isn't valid XML", broken.Output, StringComparison.Ordinal);
        Assert.EndsWith("nuget.org: a Trusted Publishing policy for this repository, publish.yml and the nuget environment, and the NUGET_USER variable.\n", broken.Output, StringComparison.Ordinal);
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

        // Forced, it updates the pin: offline that fails, and nothing is rewritten, the manifest byte for byte.
        _repo.Write(".github/workflows/publish.yml", "name: Mine\n");
        var manifest = File.ReadAllBytes(_repo.Path("dotnet-tools.json"));
        await Assert.ThrowsAsync<KeyBumpException>(() => PinAsync(force: true));
        Assert.Equal("name: Mine\n", _repo.Read(".github/workflows/publish.yml"));
        Assert.Equal(manifest, File.ReadAllBytes(_repo.Path("dotnet-tools.json")));
    }

    [Theory]
    [InlineData("""  "keybump": { "version": "0.*", "commands": ["keybump"] }""", "keybump isn't a tool dotnet can restore")]
    [InlineData("""  "other": { "version": "bad!", "commands": ["other"] }""", "other isn't a tool dotnet can restore")]
    [InlineData("""  "keybump": { "version": "0.4.0", "commands": [] }""", "keybump isn't a tool dotnet can restore")]
    [InlineData("TOP", "\"version\": 1")]
    [InlineData("FORMAT", "\"version\": 1")]
    [InlineData("ROOT", "\"isRoot\" true or false")]
    [InlineData("""  "keybump": "0.4.0" """, "keybump isn't a tool dotnet can restore")]
    [InlineData("""  "keybump": { "version": "0.4.0", "commands": ["keybump"] }, "KeyBump": { "version": "0.3.0", "commands": ["keybump"] }""", "pins KeyBump 2 times")]
    [InlineData("""  "keybump": { "version": "0.4.0", "commands": ["keybump", null] }""", "isn't a tool dotnet can restore")]
    [InlineData("""  "other": { "version": "1.0.0" }, "keybump": { "version": "0.4.0", "commands": ["keybump"] }""", "other isn't a tool dotnet can restore")]
    public async Task A_pin_dotnet_couldnt_restore_is_refused(string entry, string message)
    {
        var keybump = """ "keybump": { "version": "0.4.0", "commands": ["keybump"] } """;
        if (entry is "TOP" or "FORMAT" or "ROOT")
        {
            _repo.Write("dotnet-tools.json", entry switch
            {
                "TOP" => $$"""{ "version": "1", "isRoot": true, "tools": { {{keybump}} } }""",
                "FORMAT" => $$"""{ "version": 1.5, "isRoot": true, "tools": { {{keybump}} } }""",
                _ => $$"""{ "version": 1, "isRoot": "yes", "tools": { {{keybump}} } }""",
            });
        }
        else
        {
            Manifest(entry);
        }


        var error = await Assert.ThrowsAsync<KeyBumpException>(() => PinAsync());

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.False(_repo.Exists(".keybump/config.json"));
    }

    [Theory]
    [InlineData("""{ "version": 1, "isRoot": true, "tools": { "keybump": { "version": "0.4.0", "commands": ["keybump"] } } }""", true)]
    [InlineData("""{ "version": 1, "isRoot": false, "tools": { "keybump": { "version": "0.4.0-rc.1", "commands": ["keybump"], "rollForward": false }, "other": { "version": "1.2", "commands": ["other"] } } }""", true)]
    [InlineData("""{ "version": 1, "tools": { "keybump": { "version": "0.4.0", "commands": ["keybump"] } } }""", false)]
    [InlineData("""{ "version": 1.5, "tools": { "keybump": { "version": "0.4.0", "commands": ["keybump"] } } }""", false)]
    [InlineData("""{ "version": 1, "isRoot": "yes", "tools": { "keybump": { "version": "0.4.0", "commands": ["keybump"] } } }""", false)]
    [InlineData("""{ "version": 1, "isRoot": true, "tools": { "keybump": { "version": "0.4.0", "commands": ["keybump", null] } } }""", false)]
    [InlineData("""{ "version": 1, "isRoot": true, "tools": { "other": { "version": "bad!", "commands": ["other"] }, "keybump": { "version": "0.4.0", "commands": ["keybump"] } } }""", false)]
    public async Task What_init_accepts_of_a_manifest_dotnet_reads(string manifest, bool accepted)
    {
        _repo.Write("dotnet-tools.json", manifest);

        var refused = await Record.ExceptionAsync(() => PinAsync());

        Assert.Equal(accepted, refused is null);
        Assert.Equal(accepted, Run(_repo.Root, "dotnet", "tool", "list", "--local") == 0);
    }

    private static int Run(string directory, string file, params string[] args)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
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
        var readme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../README.md")).ReplaceLineEndings("\n");
        var actionRef = ActionRef().Match(readme).Groups[1].Value;

        Assert.Equal(Init.PublishWorkflow(actionRef, Init.Sdk.GlobalJson, "main"), Block(readme, "# .github/workflows/publish.yml"));
        Assert.Equal(Init.CheckWorkflow(Init.Sdk.GlobalJson), Block(readme, "# .github/workflows/keybump.yml"));
    }

    /// <summary>Each job, the jobs it waits for, and the condition it runs on.</summary>
    private static List<(string Job, string? Needs, string? If)> Gates(string workflow) =>
        [.. JobBlock().Matches(workflow[workflow.IndexOf("\njobs:\n", StringComparison.Ordinal)..]).Select(m => (
            m.Groups[1].Value,
            NeedsLine().Match(m.Groups[2].Value) is { Success: true } n ? n.Groups[1].Value : (string?)null,
            IfLine().Match(m.Groups[2].Value) is { Success: true } g ? g.Groups[1].Value : (string?)null))];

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

    [GeneratedRegex(@"^    if: (.+)$", RegexOptions.Multiline)]
    private static partial Regex IfLine();

    [GeneratedRegex(@"^    needs: (.+)$", RegexOptions.Multiline)]
    private static partial Regex NeedsLine();
}
