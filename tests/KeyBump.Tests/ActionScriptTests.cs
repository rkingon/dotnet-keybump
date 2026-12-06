using System.Diagnostics;

namespace KeyBump.Tests;

/// <summary>
/// The actions' scripts run as a workflow runs them: against a real remote (a bare repository), with this build of
/// KeyBump on PATH, and gh and nuget push stood in for by stubs that log what they were asked and, for a release, tag.
/// </summary>
public sealed class ActionScriptTests : IDisposable
{
    private static readonly string Scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../actions/scripts"));
    private readonly string _root = Directory.CreateTempSubdirectory("keybump-actions-").FullName;
    private readonly TempRepo _work;

    public ActionScriptTests()
    {
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var dotnet = RealDotnet();
        Script(bin, "keybump", $"exec '{dotnet}' '{Path.Combine(AppContext.BaseDirectory, "keybump.dll")}' \"$@\"");
        Script(bin, "gh", """
            echo "gh $*" >> "$STUB_LOG"
            case "$1 $2" in
              "pr list") echo "${GH_PR_NUMBER:-}" ;;
              "release create") git tag "$3" "$5" ;;
            esac
            """);
        Script(bin, "dotnet", $"""
            if [ "$1" = nuget ]; then echo "push $3" >> "$STUB_LOG"; exit 0; fi
            exec '{dotnet}' "$@"
            """);

        Run(_root, "git", "init", "-q", "--bare", "-b", "main", "origin.git");
        _work = new TempRepo();
        _work.Git("remote", "add", "origin", Path.Combine(_root, "origin.git"));
        _work.Write(".keybump/config.json", """{ "packages": ["Acme"] }""")
            .Write("CHANGELOG.md", "# Changelog\n\n## 0.1.0 (2026-01-01)\n\nFirst.\n")
            .Commit("0.1.0");
        _work.Git("tag", "v0.1.0");
        _work.Git("push", "-q", "origin", "main", "v0.1.0");
    }

    private string Log => Path.Combine(_root, "stub.log");

    private string[] Logged => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    public void Dispose()
    {
        _work.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_release_pr_is_drafted_from_the_base_and_opened()
    {
        Change("a", "minor");

        var result = await RunAsync("release-pr.sh");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("## 0.2.0 (", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("TODO(keybump)", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains(Logged, l => l.StartsWith("gh pr create --base main --head keybump/release --title Release 0.2.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rebuild_starts_from_the_base_tip_and_keeps_the_written_summary()
    {
        Change("a", "minor");
        var old = _work.Git("rev-parse", "HEAD").Trim();
        await RunAsync("release-pr.sh");

        // A person writes the summary on the release branch; meanwhile another change lands on main.
        using (var person = Clone())
        {
            person.Git("checkout", "-q", "keybump/release");
            person.Write("CHANGELOG.md", person.Read("CHANGELOG.md").Replace(global::KeyBump.Changelog.Draft, "Written by a person.", StringComparison.Ordinal))
                .Commit("summary");
            person.Git("push", "-q", "origin", "keybump/release");
        }

        Change("b", "patch");

        // An event replayed from before both: the rebuild still starts from main as it is now.
        var result = await RunAsync("release-pr.sh", ("GITHUB_SHA", old), ("GH_PR_NUMBER", "7"));

        Assert.Equal(0, result.ExitCode);
        var changelog = Remote("keybump/release:CHANGELOG.md");
        Assert.Contains("\n\nWritten by a person.\n", changelog, StringComparison.Ordinal);
        Assert.Contains("- b", changelog, StringComparison.Ordinal);
        Assert.Contains(Logged, l => l.StartsWith("gh pr edit 7 --base main --title Release 0.2.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_release_branch_is_never_the_base()
    {
        Change("a", "minor");
        var before = RemoteSha("main");

        var result = await RunAsync("release-pr.sh", ("BRANCH", "main"));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal(before, RemoteSha("main"));
    }

    [Fact]
    public async Task A_branch_whose_name_ends_the_same_isnt_the_release_branch()
    {
        Change("a", "minor");
        _work.Git("push", "-q", "origin", "HEAD:refs/heads/backup/keybump/release");

        var result = await RunAsync("release-pr.sh");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("TODO(keybump)", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_pending_drafts_nothing()
    {
        var result = await RunAsync("release-pr.sh");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(Logged);
        Assert.Null(RemoteSha("keybump/release"));
    }

    [Fact]
    public async Task Publish_ships_each_release_oldest_first_and_a_rerun_resumes_where_it_stopped()
    {
        var second = Release("0.2.0");
        var third = Release("0.3.0");

        var failed = await RunAsync("publish.sh", ("PACK", """[ "$VERSION" != 0.3.0 ] && echo pkg > "$OUT/Acme.$VERSION.nupkg" """));

        Assert.NotEqual(0, failed.ExitCode);
        Assert.Equal([$"push {_root}/temp/keybump-packages/0.2.0/*.nupkg", $"gh release create v0.2.0 --target {second} --title v0.2.0 --notes-file {_root}/temp/keybump-notes.md"], Logged);

        File.Delete(Log);
        var rerun = await RunAsync("publish.sh");

        Assert.Equal(0, rerun.ExitCode);
        Assert.Equal([$"push {_root}/temp/keybump-packages/0.3.0/*.nupkg", $"gh release create v0.3.0 --target {third} --title v0.3.0 --notes-file {_root}/temp/keybump-notes.md"], Logged);
    }

    [Fact]
    public async Task A_pack_that_leaves_nothing_publishes_nothing()
    {
        Release("0.2.0");
        Directory.CreateDirectory(Path.Combine(_root, "temp/keybump-packages/0.2.0"));
        File.WriteAllText(Path.Combine(_root, "temp/keybump-packages/0.2.0/Acme.stale.nupkg"), "stale");

        var result = await RunAsync("publish.sh", ("PACK", "true"));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("pack left no .nupkg", result.Output, StringComparison.Ordinal);
        Assert.Empty(Logged);
    }

    [Fact]
    public async Task With_everything_published_publish_does_nothing()
    {
        var result = await RunAsync("publish.sh");

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(Logged);
    }

    private void Change(string name, string bump)
    {
        _work.Git("checkout", "-q", "main");
        _work.Git("pull", "-q", "--ff-only", "origin", "main");
        _work.Write($".keybump/{name}.md", $"---\nbump: {bump}\n---\n## Acme\n- {name}\n").Commit(name);
        _work.Git("push", "-q", "origin", "main");
    }

    private string Release(string version)
    {
        var changelog = _work.Read("CHANGELOG.md").Replace("# Changelog\n\n", $"# Changelog\n\n## {version} (2026-01-02)\n\nV{version}.\n\n", StringComparison.Ordinal);
        _work.Write("CHANGELOG.md", changelog).Commit(version);
        return _work.Git("rev-parse", "HEAD").Trim();
    }

    private TempRepo Clone()
    {
        var clone = new TempRepo();
        clone.Git("remote", "add", "origin", Path.Combine(_root, "origin.git"));
        clone.Git("fetch", "-q", "origin");
        clone.Git("checkout", "-q", "-B", "main", "origin/main");
        return clone;
    }

    private string Remote(string spec) => Run(Path.Combine(_root, "origin.git"), "git", "show", spec).Output;

    private string? RemoteSha(string branch)
    {
        var result = Run(Path.Combine(_root, "origin.git"), "git", "rev-parse", "-q", "--verify", $"refs/heads/{branch}");
        return result.ExitCode == 0 ? result.Output.Trim() : null;
    }

    private async Task<(int ExitCode, string Output)> RunAsync(string script, params (string Name, string Value)[] env)
    {
        var start = new ProcessStartInfo("bash", [Path.Combine(Scripts, script)])
        {
            WorkingDirectory = _work.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["PATH"] = $"{Path.Combine(_root, "bin")}:{Environment.GetEnvironmentVariable("PATH")}";
        start.Environment["STUB_LOG"] = Log;
        start.Environment["RUNNER_TEMP"] = Directory.CreateDirectory(Path.Combine(_root, "temp")).FullName;
        start.Environment["GITHUB_SERVER_URL"] = "https://github.com";
        start.Environment["GITHUB_REPOSITORY"] = "acme/acme";
        start.Environment["GITHUB_SHA"] = _work.Git("rev-parse", "HEAD").Trim();
        start.Environment["BRANCH"] = "keybump/release";
        start.Environment["BASE"] = "main";
        start.Environment["PACK"] = """echo pkg > "$OUT/Acme.$VERSION.nupkg" """;
        start.Environment["SOURCE"] = "https://example.invalid/v3/index.json";
        start.Environment["LINK_BASE"] = "https://github.com/acme/acme/blob/v{version}/";
        foreach (var (name, value) in env)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    private static void Script(string bin, string name, string body)
    {
        var path = Path.Combine(bin, name);
        File.WriteAllText(path, $"#!/usr/bin/env bash\n{body}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The dotnet the stubs fall through to, found before they shadow it.</summary>
    private static string RealDotnet() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, "dotnet")).First(File.Exists);

    private static (int ExitCode, string Output) Run(string directory, string file, params string[] args)
    {
        var start = new ProcessStartInfo(file, args) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
