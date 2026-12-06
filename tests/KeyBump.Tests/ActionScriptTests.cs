using System.Diagnostics;

namespace KeyBump.Tests;

/// <summary>
/// The actions' scripts run as a workflow runs them: in a clone of a real remote (a bare repository), with this build of
/// KeyBump on PATH. gh and nuget push are stubs that log what they were asked; creating a release tags the remote, as
/// GitHub does, so a rerun has to fetch it like a fresh checkout would.
/// </summary>
public sealed class ActionScriptTests : IDisposable
{
    private static readonly string Scripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../actions/scripts"));

    // A real package: a zip whose nuspec carries the version, which publish reads before pushing.
    private const string Pack = """
        cd "$OUT"
        printf '<package><metadata><id>Acme</id><version>%s</version></metadata></package>' "${PACKED:-$VERSION}" > Acme.nuspec
        zip -q "Acme.$VERSION.nupkg" Acme.nuspec
        rm Acme.nuspec
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("keybump-actions-").FullName;
    private readonly string _origin;
    private readonly TempRepo _work;

    public ActionScriptTests()
    {
        _origin = Path.Combine(_root, "origin.git");
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var dotnet = RealDotnet();
        Script(bin, "keybump", $"exec '{dotnet}' '{Path.Combine(AppContext.BaseDirectory, "keybump.dll")}' \"$@\"");
        Script(bin, "gh", """
            echo "gh $*" >> "$STUB_LOG"
            case "$1 $2" in
              api*) echo "${GH_PR_NUMBER:-}" ;;
              "release create") git -C '{ORIGIN}' tag "$3" "$5" ;;
            esac
            """.Replace("{ORIGIN}", _origin, StringComparison.Ordinal));
        Script(bin, "dotnet", $"""
            if [ "$1" = nuget ]; then echo "push $3" >> "$STUB_LOG"; exit 0; fi
            exec '{dotnet}' "$@"
            """);

        Run(_root, "git", "init", "-q", "--bare", "-b", "main", "origin.git");
        _work = Clone();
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
    public async Task A_release_pr_is_drafted_from_a_shallow_checkout_and_opened()
    {
        Change("a", "minor");
        using var shallow = Clone(depth: 1);

        var result = await RunAsync(shallow, "release-pr.sh");

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("## 0.2.0 (", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains("TODO(keybump)", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains(Logged, l => l == "gh api repos/acme/acme/pulls?state=open&head=acme:keybump/release --jq .[0].number // empty");
        Assert.Contains(Logged, l => l.StartsWith("gh pr create --base main --head keybump/release --title Release 0.2.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rebuild_starts_from_the_base_tip_and_keeps_the_written_summary()
    {
        Change("a", "minor");
        var old = _work.Git("rev-parse", "HEAD").Trim();
        await RunAsync(_work, "release-pr.sh");
        Summarize("Written by a person.");
        Change("b", "patch");

        // An event replayed from before both: the rebuild still starts from main as it is now.
        var result = await RunAsync(_work, "release-pr.sh", ("GITHUB_SHA", old), ("GH_PR_NUMBER", "7"));

        Assert.True(result.ExitCode == 0, result.Output);
        var changelog = Remote("keybump/release:CHANGELOG.md");
        Assert.Contains("\n\nWritten by a person.\n", changelog, StringComparison.Ordinal);
        Assert.Contains("- b", changelog, StringComparison.Ordinal);
        Assert.Contains(Logged, l => l.StartsWith("gh pr edit 7 --base main --title Release 0.2.0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rebuild_that_loses_its_lease_starts_again_and_keeps_what_was_written_meanwhile()
    {
        Change("a", "minor");
        await RunAsync(_work, "release-pr.sh");
        Change("b", "patch");

        // Someone writes the summary after the rebuild read the branch and before it pushes: a keybump that races once,
        // as the release is drafted. The push's lease is then stale, so it reads again.
        var race = Directory.CreateDirectory(Path.Combine(_root, "race")).FullName;
        Script(race, "keybump", $"""
            if [ "$1" = release ] && [ ! -f '{_root}/raced' ]; then
              touch '{_root}/raced'
              (cd '{_root}' && rm -rf racer && git clone -q '{_origin}' racer && cd racer \
                && git -c user.email=t@e -c user.name=T checkout -q keybump/release \
                && sed -i.bak 's/^TODO(keybump): what this release is\.$/Written meanwhile./' CHANGELOG.md && rm CHANGELOG.md.bak \
                && git -c user.email=t@e -c user.name=T commit -q -am summary && git push -q origin keybump/release)
            fi
            exec '{Path.Combine(_root, "bin", "keybump")}' "$@"
            """);

        var result = await RunAsync(_work, "release-pr.sh", ("PATH", $"{race}:{Path.Combine(_root, "bin")}:{Environment.GetEnvironmentVariable("PATH")}"));

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("moved while it was rebuilt; again (1 of 3)", result.Output, StringComparison.Ordinal);
        var changelog = Remote("keybump/release:CHANGELOG.md");
        Assert.Contains("\n\nWritten meanwhile.\n", changelog, StringComparison.Ordinal);
        Assert.Contains("- b", changelog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_release_branch_is_never_the_base()
    {
        Change("a", "minor");
        var before = RemoteSha("main");

        var result = await RunAsync(_work, "release-pr.sh", ("BRANCH", "main"));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal(before, RemoteSha("main"));
    }

    [Theory]
    [InlineData("backup/keybump/release")]
    [InlineData("backup/refs/heads/keybump/release")]
    public async Task A_branch_whose_name_only_ends_the_same_isnt_the_release_branch(string other)
    {
        Change("a", "minor");
        _work.Git("push", "-q", "origin", $"HEAD:refs/heads/{other}");

        var result = await RunAsync(_work, "release-pr.sh");

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Contains("TODO(keybump)", Remote("keybump/release:CHANGELOG.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_pending_drafts_nothing()
    {
        var result = await RunAsync(_work, "release-pr.sh");

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Empty(Logged);
        Assert.Null(RemoteSha("keybump/release"));
    }

    [Fact]
    public async Task Publish_ships_each_release_oldest_first_and_a_rerun_from_a_fresh_checkout_resumes()
    {
        var second = Release("0.2.0");
        var third = Release("0.3.0");

        using (var first = Clone())
        {
            var failed = await RunAsync(first, "publish.sh", ("PACK", $"[ \"$VERSION\" != 0.3.0 ]\n{Pack}"));
            Assert.NotEqual(0, failed.ExitCode);
        }

        Assert.Equal([Pushed("0.2.0"), Released("0.2.0", second)], Logged);
        File.Delete(Log);

        using var rerun = Clone();
        var result = await RunAsync(rerun, "publish.sh");

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal([Pushed("0.3.0"), Released("0.3.0", third)], Logged);
    }

    [Theory]
    [InlineData("true", "holds no .nupkg")]
    [InlineData("""PACKED=9.9.9""", "is Acme 9.9.9, not 0.2.0")]
    public async Task A_pack_that_doesnt_leave_this_version_publishes_nothing(string pack, string message)
    {
        Release("0.2.0");
        var stale = Directory.CreateDirectory(Path.Combine(_root, "temp/keybump-packages/0.2.0")).FullName;
        File.WriteAllText(Path.Combine(stale, "Acme.stale.nupkg"), "stale");
        using var clone = Clone();

        var result = await RunAsync(clone, "publish.sh", ("PACK", pack == "true" ? "true" : $"{pack}\n{Pack}"));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Output, StringComparison.Ordinal);
        Assert.Empty(Logged);
    }

    [Fact]
    public async Task With_everything_published_publish_does_nothing()
    {
        var result = await RunAsync(_work, "publish.sh");

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Empty(Logged);
    }

    [Theory]
    [InlineData("""{ "version": 1, "tools": { "keybump": { "version": "0.*" } } }""", "isn't one exact version")]
    [InlineData("""{ "version": 1, "tools": [] }""", "pins no KeyBump")]
    [InlineData("""{ "version": 1, "tools": { "keybump": "0.4.0" } }""", "pins no KeyBump")]
    [InlineData("{ not json", "pins no KeyBump")]
    [InlineData(null, "Use the KeyBump actions at a release tag")]
    public async Task The_installer_takes_only_an_exact_pin(string? manifest, string message)
    {
        if (manifest is not null)
        {
            _work.Write("dotnet-tools.json", manifest);
        }

        var result = await RunAsync(_work, "install.sh", ("ACTION_REF", "main"));

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(message, result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_installer_runs_a_build_from_outside_the_checkout()
    {
        var build = Path.Combine(_work.Root, "bin-build");
        CopyDirectory(AppContext.BaseDirectory, build);

        var result = await RunAsync(_work, "install.sh", ("KEYBUMP_DLL", Path.Combine(build, "keybump.dll")));
        Assert.True(result.ExitCode == 0, result.Output);

        // The checkout's copy goes (a publish cleans the tree); the installed keybump still runs.
        Directory.Delete(build, recursive: true);
        var installed = Path.Combine(_root, "temp/keybump-bin/keybump");
        Assert.Equal("0.1.0\n", Run(_work.Root, installed, "latest").Output);
        Assert.Equal(Path.Combine(_root, "temp/keybump-bin") + "\n", File.ReadAllText(Path.Combine(_root, "github_path")));
    }

    private string Pushed(string version) => $"push {_root}/temp/keybump-packages/{version}/*.nupkg";

    private string Released(string version, string commit) =>
        $"gh release create v{version} --target {commit} --title v{version} --notes-file {_root}/temp/keybump-notes.md";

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
        _work.Git("push", "-q", "origin", "main");
        return _work.Git("rev-parse", "HEAD").Trim();
    }

    private void Summarize(string summary)
    {
        using var person = Clone();
        person.Git("checkout", "-q", "keybump/release");
        person.Write("CHANGELOG.md", person.Read("CHANGELOG.md").Replace(global::KeyBump.Changelog.Draft, summary, StringComparison.Ordinal)).Commit("summary");
        person.Git("push", "-q", "origin", "keybump/release");
    }

    private TempRepo Clone(int? depth = null)
    {
        var clone = new TempRepo();
        clone.Git("remote", "add", "origin", $"file://{_origin}");
        clone.Git(depth is { } d ? ["fetch", "-q", "--tags", "--depth", d.ToString(System.Globalization.CultureInfo.InvariantCulture), "origin"] : ["fetch", "-q", "--tags", "origin"]);
        if (RemoteSha("main") is not null)
        {
            clone.Git("checkout", "-q", "-B", "main", "origin/main");
        }

        return clone;
    }

    private string Remote(string spec) => Run(_origin, "git", "show", spec).Output;

    private string? RemoteSha(string branch)
    {
        var result = Run(_origin, "git", "rev-parse", "-q", "--verify", $"refs/heads/{branch}");
        return result.ExitCode == 0 ? result.Output.Trim() : null;
    }

    private async Task<(int ExitCode, string Output)> RunAsync(TempRepo repo, string script, params (string Name, string Value)[] env)
    {
        var start = new ProcessStartInfo("bash", [Path.Combine(Scripts, script)])
        {
            WorkingDirectory = repo.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["PATH"] = $"{Path.Combine(_root, "bin")}:{Environment.GetEnvironmentVariable("PATH")}";
        start.Environment["STUB_LOG"] = Log;
        start.Environment["RUNNER_TEMP"] = Directory.CreateDirectory(Path.Combine(_root, "temp")).FullName;
        start.Environment["GITHUB_PATH"] = Path.Combine(_root, "github_path");
        start.Environment["GITHUB_SERVER_URL"] = "https://github.com";
        start.Environment["GITHUB_REPOSITORY"] = "acme/acme";
        start.Environment["GITHUB_SHA"] = repo.Git("rev-parse", "HEAD").Trim();
        start.Environment["BRANCH"] = "keybump/release";
        start.Environment["BASE"] = "main";
        start.Environment["PACK"] = Pack;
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
        File.WriteAllText(path, $"#!/usr/bin/env bash\nset -e\n{body}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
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
