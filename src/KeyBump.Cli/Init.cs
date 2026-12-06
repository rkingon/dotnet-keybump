using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KeyBump;

/// <summary>Which KeyBump this is: a release names the version init pins and the actions' tag; any other build is local.</summary>
internal sealed record ToolIdentity(string? Release)
{
    public static ToolIdentity Current { get; } = Read();

    public string ActionRef => Release is null ? "main" : $"v{Release}";

    private static ToolIdentity Read()
    {
        var assembly = typeof(ToolIdentity).Assembly;
        var released = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a is { Key: "KeyBumpRelease", Value: "true" });
        var version = (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];
        return new ToolIdentity(released && Changelog.IsVersion(version) ? version : null);
    }
}

/// <summary>
/// Sets a repository up for KeyBump: the tool pinned in its own manifest, its config, and the two workflows. What's
/// there already is kept unless forced. It reports what it wrote or kept, what KeyBump's own commands say of the
/// repository, and a fixed list of what needs a person; it never guesses at a file it kept.
/// </summary>
internal static partial class Init
{
    // The release branch release-pr drafts on by default: git can't hold it beside a branch that is it, or a folder of it.
    private const string ReleaseBranch = "keybump/release";

    private static bool Collides(string branch) =>
        branch == ReleaseBranch || ReleaseBranch.StartsWith(branch + "/", StringComparison.Ordinal) || branch.StartsWith(ReleaseBranch + "/", StringComparison.Ordinal);

    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public enum Sdk
    {
        GlobalJson,
        Latest,
    }

    public static async Task<int> RunAsync(string root, bool force, bool tool, string? branch, ToolIdentity identity, TextWriter output)
    {
        // What publish.yml will name is settled before anything is written, and only when it will be written; then the
        // pin, the step that can fail.
        var keptPublish = File.Exists(Path.Combine(root, ".github", "workflows", "publish.yml")) && !force;
        var (named, from) = branch is null ? await Git.DefaultBranchAsync(root).ConfigureAwait(false) : (branch, "--branch");
        var solution = SolutionOf(root);
        if (!keptPublish)
        {
            var (formatted, _, _) = await Shell.TryRunAsync("git", ["check-ref-format", "--branch", named], root).ConfigureAwait(false);
            if (formatted != 0 || !WorkflowSafe().IsMatch(named) || Collides(named))
            {
                throw new KeyBumpException($"'{named}' ({from}) can't be written into a workflow trigger as a plain branch name: pass --branch <name>, or edit the trigger yourself.");
            }
        }

        branch = named;
        var done = new List<string>();
        if (tool)
        {
            done.Add(await PinAsync(root, identity, force).ConfigureAwait(false));
        }

        var sdk = File.Exists(Path.Combine(root, "global.json")) ? Sdk.GlobalJson : Sdk.Latest;
        var testingPlatform = TestingPlatform(root);

        done.Add(await WriteAsync(root, $"{ChangeFile.Directory}/config.json", ConfigJson(solution), "every key optional, these are the defaults", force).ConfigureAwait(false));
        done.Add(await WriteAsync(root, $"{ChangeFile.Directory}/README.md", Readme, "for whoever opens the folder", force).ConfigureAwait(false));
        done.Add(await WriteAsync(root, ".github/workflows/keybump.yml", CheckWorkflow(sdk), "checks each pull request's changes", force).ConfigureAwait(false));
        done.Add(await WriteAsync(root, ".github/workflows/publish.yml", PublishWorkflow(identity.ActionRef, sdk, branch, testingPlatform),
            $"release pull request and publishing on {branch}, from {from}; actions at {identity.ActionRef}", force).ConfigureAwait(false));

        await output.WriteLineAsync("keybump: set up").ConfigureAwait(false);
        foreach (var line in done)
        {
            await output.WriteLineAsync(line).ConfigureAwait(false);
        }

        await output.WriteLineAsync("\nStill to do:").ConfigureAwait(false);
        foreach (var note in await NotesAsync(root, identity, keptPublish).ConfigureAwait(false))
        {
            await output.WriteLineAsync($"  - {note}").ConfigureAwait(false);
        }

        return 0;
    }

    public static string CheckWorkflow(Sdk sdk) => $$$"""
        name: Changelog

        # Every change well-formed, and a pull request that touches a watched path adds one. The no-changelog label lifts
        # that requirement, never the validation.
        on:
          pull_request:
            types: [opened, synchronize, reopened, labeled, unlabeled]

        permissions:
          contents: read

        jobs:
          keybump:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v7
                with:
                  fetch-depth: 0
              - uses: actions/setup-dotnet@v6
                with:
                  {{{SdkInput(sdk)}}}
              - run: dotnet tool restore
              - run: dotnet keybump check
              - if: ${{ !contains(github.event.pull_request.labels.*.name, 'no-changelog') }}
                run: dotnet keybump check --base "origin/$BASE"
                env:
                  BASE: ${{ github.base_ref }}

        """;

    /// <remarks>
    /// The release branch is named once, in the trigger: the release pull request is drafted from and merges into the
    /// branch the run is on. Plan and publish read history, so they check out all of it; the release pull request needs
    /// none.
    /// </remarks>
    /// <param name="testingPlatform">dotnet test runs Microsoft.Testing.Platform, which takes a solution by --solution.</param>
    public static string PublishWorkflow(string actionRef, Sdk sdk, string branch, bool testingPlatform) => $$$"""
        name: Publish

        # Every push to {{{branch}}}: pending changes become a release pull request, and each release merged but not yet
        # tagged is published from the commit that made it, oldest first. nuget.org Trusted Publishing is bound to this
        # file's name and the nuget environment.
        on:
          push:
            branches: ['{{{branch}}}']

        permissions:
          contents: read

        concurrency:
          group: publish
          cancel-in-progress: false

        jobs:
          plan:
            runs-on: ubuntu-latest
            outputs:
              pending: ${{ steps.plan.outputs.pending }}
              releases: ${{ steps.plan.outputs.releases }}
            steps:
              - uses: actions/checkout@v7
                with:
                  fetch-depth: 0
              - uses: actions/setup-dotnet@v6
                with:
                  {{{SdkInput(sdk)}}}
              - id: plan
                uses: rkingon/dotnet-keybump/actions/plan@{{{actionRef}}}

          # Every run, whatever plan decided: it drafts the release when changes wait, and withdraws its pull request
          # when none do; neither reads history.
          release-pr:
            runs-on: ubuntu-latest
            permissions:
              contents: write
              pull-requests: write
            steps:
              - uses: actions/checkout@v7
                with:
                  token: ${{ secrets.KEYBUMP_TOKEN || github.token }}
              - uses: actions/setup-dotnet@v6
                with:
                  {{{SdkInput(sdk)}}}
              - uses: rkingon/dotnet-keybump/actions/release-pr@{{{actionRef}}}
                with:
                  github-token: ${{ secrets.KEYBUMP_TOKEN || github.token }}

          publish:
            needs: plan
            if: fromJSON(needs.plan.outputs.releases || '[]')[0] != null
            runs-on: ubuntu-latest
            environment: nuget
            permissions:
              contents: write
              id-token: write
            steps:
              - uses: actions/checkout@v7
                with:
                  fetch-depth: 0
              - uses: actions/setup-dotnet@v6
                with:
                  {{{SdkInput(sdk)}}}
              - id: login
                uses: NuGet/login@v1
                with:
                  user: ${{ vars.NUGET_USER }}
              - uses: rkingon/dotnet-keybump/actions/publish@{{{actionRef}}}
                with:
                  nuget-api-key: ${{ steps.login.outputs.NUGET_API_KEY }}
                  pack: |
                    dotnet build ${SOLUTION:+"$SOLUTION"} -c Release -p:Version="$VERSION"
                    dotnet test {{{(testingPlatform ? "${SOLUTION:+--solution \"$SOLUTION\"}" : "${SOLUTION:+\"$SOLUTION\"}")}}} -c Release --no-build
                    dotnet pack ${SOLUTION:+"$SOLUTION"} -c Release --no-build -p:Version="$VERSION" -o "$OUT"

        """;

    /// <summary>Whether global.json sets dotnet test's runner to Microsoft.Testing.Platform.</summary>
    private static bool TestingPlatform(string root)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "global.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return json.RootElement.TryGetProperty("test", out var test) && test.ValueKind == JsonValueKind.Object
                && test.TryGetProperty("runner", out var runner) && runner.ValueKind == JsonValueKind.String && runner.GetString() == "Microsoft.Testing.Platform";
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return false;
        }
    }

    private static string SdkInput(Sdk sdk) => sdk == Sdk.GlobalJson ? "global-json-file: global.json" : "dotnet-version: 10.0.x";

    /// <summary>The solution config names, kept when a forced config is rewritten; none when config doesn't load.</summary>
    private static string? SolutionOf(string root)
    {
        string? solution;
        try
        {
            solution = Config.Load(root).Solution;
        }
        catch (KeyBumpException)
        {
            return null;
        }

        return solution;
    }

    private static async Task<string> WriteAsync(string root, string path, string content, string what, bool force)
    {
        var full = Path.Combine(root, path);
        if (File.Exists(full) && !force)
        {
            return $"  kept     {path} (--force rewrites it)";
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, content.ReplaceLineEndings("\n")).ConfigureAwait(false);
        return $"  wrote    {path} ({what})";
    }

    private static async Task<string> PinAsync(string root, ToolIdentity identity, bool force)
    {
        if (identity.Release is not { } release)
        {
            return "  skipped  the tool manifest (this KeyBump is a local build: install a release with dotnet tool install --local KeyBump)";
        }

        var manifest = ToolManifest.Find(root);
        if (manifest?.Pin == release)
        {
            return $"  kept     KeyBump {release} in {manifest.Path}";
        }

        if (manifest?.Pin is { } other && !force)
        {
            return $"  kept     KeyBump {other} in {manifest.Path} (this is {release}: --force pins it)";
        }

        var created = manifest is null;
        if (manifest is null)
        {
            await Shell.RunAsync("dotnet", ["new", "tool-manifest"], root).ConfigureAwait(false);
            manifest = ToolManifest.Find(root) ?? throw new KeyBumpException("dotnet new tool-manifest wrote no manifest at the repository's root.");
        }

        var original = await File.ReadAllBytesAsync(Path.Combine(root, manifest.Path)).ConfigureAwait(false);

        // Named outright: left to choose, dotnet would write the first manifest it finds, which can be a parent's.
        string[] pin = manifest.Pin is null
            ? ["tool", "install", "KeyBump", "--version", release, "--tool-manifest", manifest.Path]
            : ["tool", "update", "KeyBump", "--version", release, "--tool-manifest", manifest.Path, "--allow-downgrade"];
        try
        {
            await Shell.RunAsync("dotnet", pin, root).ConfigureAwait(false);
        }
        catch (KeyBumpException ex)
        {
            // dotnet can rewrite the manifest before it fails: what was there is put back, or what it made removed.
            if (created)
            {
                File.Delete(Path.Combine(root, manifest.Path));
            }
            else
            {
                await File.WriteAllBytesAsync(Path.Combine(root, manifest.Path), original).ConfigureAwait(false);
            }

            throw new KeyBumpException($"Couldn't pin KeyBump {release}, so nothing was written: {ex.Message}", ex);
        }

        return manifest.Pin is null ? $"  pinned   KeyBump {release} in {manifest.Path}" : $"  pinned   KeyBump {release} in {manifest.Path}, was {manifest.Pin}";
    }

    /// <summary>What KeyBump's own commands say of the repository as committed, in their own words, then what needs a person.</summary>
    private static async Task<List<string>> NotesAsync(string root, ToolIdentity identity, bool keptPublish)
    {
        var notes = new List<string>();
        var (_, checkLog) = await RunAsync(root, "check").ConfigureAwait(false);
        notes.Add($"keybump check:\n{Indented(checkLog)}");
        var (planned, planLog) = await RunAsync(root, "unpublished").ConfigureAwait(false);
        notes.Add($"keybump unpublished:\n{Indented(planLog.Length == 0 ? "(nothing)" : planLog)}");

        try
        {
            // The first release is due when nothing is committed to publish and the committed changelog names no release.
            var born = await Git.ResolvesAsync(root, "HEAD").ConfigureAwait(false);
            var config = born ? await Config.AtAsync(root, "HEAD").ConfigureAwait(false) : Config.Default;
            var committed = born ? await Git.ShowAsync(root, "HEAD", config.Changelog).ConfigureAwait(false) : null;
            if (committed is not null && Changelog.HasUnreleased(committed))
            {
                notes.Add($"{config.Changelog} has an Unreleased section: move its notes into a change and delete the heading. Nothing releases while it's there.");
            }

            if (planned == 0 && planLog.Length == 0 && Changelog.Latest(committed) is null)
            {
                notes.Add("First release: dotnet keybump add --bump minor, write what it is, commit it, then dotnet keybump release 0.1.0 --summary \"...\".");
            }
        }
        catch (KeyBumpException ex)
        {
            notes.Add(ex.Message);
        }

        if (keptPublish)
        {
            notes.Add("publish.yml was kept as it was: compare it with the README's (Releasing in CI). Its name is what nuget.org Trusted Publishing is bound to.");
        }

        if (identity.Release is null)
        {
            notes.Add("This KeyBump isn't a release, so a workflow it wrote uses the actions at main, which they refuse: pin them to a release tag.");
        }

        notes.Add("GitHub: Settings → Actions → General → allow GitHub Actions to create and approve pull requests.");
        notes.Add("nuget.org: a Trusted Publishing policy for this repository, publish.yml and the nuget environment, and the NUGET_USER variable.");
        return notes;
    }

    private static string Indented(string log) => string.Join('\n', log.Split('\n').Select(l => $"      {l}"));

    private static async Task<(int ExitCode, string Log)> RunAsync(string root, string command)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        var exitCode = await CliApp.RunAsync([command], writer, writer, root).ConfigureAwait(false);
        return (exitCode, writer.ToString().Trim());
    }

    [GeneratedRegex("^[A-Za-z0-9._/-]+$")]
    private static partial Regex WorkflowSafe();

    /// <summary>The defaults, and the solution config named, so a forced rewrite keeps what the workflow packs.</summary>
    private static string ConfigJson(string? solution) => $$"""
        {
          // Every key is optional; these are the defaults. https://github.com/rkingon/dotnet-keybump#configuration
        {{(solution is null ? "" : $"  \"solution\": {JsonSerializer.Serialize(solution, Json)},\n")}}  "sections": ["Upgrading", "@packages", "Docs", "Decisions"],
          "watch": ["src/**"]
        }

        """;

    private const string Readme = """
        # Changes waiting for the next release

        Each pull request that changes something users would notice adds a file here: `dotnet keybump add --bump minor`,
        then write what changed under its sections, in the words the changelog should use. Don't edit `CHANGELOG.md`;
        the release merges these into it and deletes them.

        `bump` is `major` (users have to change something), `minor` (something new) or `patch` (a fix).

        """;
}
