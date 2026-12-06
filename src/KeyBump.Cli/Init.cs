using System.Reflection;
using System.Text.Json;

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
/// Sets a repository up for KeyBump: the tool pinned in its manifest, its config, and the two workflows. What's there
/// already is kept unless forced; what needs a person (the changelog, GitHub and nuget.org settings) is said, not done.
/// </summary>
internal static class Init
{
    public static async Task<int> RunAsync(string root, bool force, bool tool, ToolIdentity identity, TextWriter output)
    {
        // The pin is the step that can fail, so it goes first: a failure leaves nothing half written.
        var lines = new List<string>();
        if (tool)
        {
            lines.Add(await PinAsync(root, identity, force).ConfigureAwait(false));
        }

        var publish = Path.Combine(root, ".github", "workflows", "publish.yml");
        var keptPublish = File.Exists(publish) && !force ? await File.ReadAllTextAsync(publish).ConfigureAwait(false) : null;
        var sdk = File.Exists(Path.Combine(root, "global.json")) ? Sdk.GlobalJson : Sdk.Latest;
        foreach (var (path, content, what) in new[]
        {
            ($"{ChangeFile.Directory}/config.json", ConfigJson, "every key optional, these are the defaults"),
            ($"{ChangeFile.Directory}/README.md", Readme, "for whoever opens the folder"),
            (".github/workflows/keybump.yml", CheckWorkflow(sdk), "checks each pull request's changes"),
            (".github/workflows/publish.yml", PublishWorkflow(identity.ActionRef, sdk), "release pull request and publishing"),
        })
        {
            lines.Add(await WriteAsync(root, path, content, what, force).ConfigureAwait(false));
        }

        await output.WriteLineAsync("keybump: set up").ConfigureAwait(false);
        foreach (var line in lines)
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

    public enum Sdk
    {
        GlobalJson,
        Latest,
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

    public static string PublishWorkflow(string actionRef, Sdk sdk) => $$$"""
        name: Publish

        # Every push to main: pending changes become a release pull request, and each release merged but not yet tagged is
        # published from the commit that made it, oldest first. nuget.org Trusted Publishing is bound to this file's name
        # and the nuget environment.
        on:
          push:
            branches: [main]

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

          release-pr:
            needs: plan
            if: needs.plan.outputs.pending == 'true'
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
            if: needs.plan.outputs.releases != '[]'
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
                    dotnet build -c Release -p:Version="$VERSION"
                    dotnet test -c Release --no-build
                    dotnet pack -c Release --no-build -p:Version="$VERSION" -o "$OUT"

        """;

    private static string SdkInput(Sdk sdk) => sdk == Sdk.GlobalJson ? "global-json-file: global.json" : "dotnet-version: 10.0.x";

    private static async Task<string> WriteAsync(string root, string path, string content, string what, bool force)
    {
        var full = Path.Combine(root, path);
        if (File.Exists(full) && !force)
        {
            return $"  kept     {path} ({what}; --force rewrites it)";
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllTextAsync(full, content).ConfigureAwait(false);
        return $"  wrote    {path} ({what})";
    }

    /// <summary>KeyBump pinned in the repository's own manifest, never one a parent directory holds.</summary>
    private static async Task<string> PinAsync(string root, ToolIdentity identity, bool force)
    {
        if (identity.Release is not { } release)
        {
            return "  skipped  the tool manifest (this KeyBump is a local build: install a release with dotnet tool install --local KeyBump)";
        }

        var manifest = Manifest(root);
        var pinned = manifest is null ? null : Pinned(root, manifest);
        if (pinned == release)
        {
            return $"  kept     KeyBump {release} in {manifest}";
        }

        if (pinned is not null && !force)
        {
            return $"  kept     KeyBump {pinned} in {manifest} (the workflows' actions are at v{release}; --force updates the pin)";
        }

        var created = manifest is null;
        if (manifest is null)
        {
            await Shell.RunAsync("dotnet", ["new", "tool-manifest"], root).ConfigureAwait(false);
            manifest = Manifest(root) ?? throw new KeyBumpException("dotnet new tool-manifest wrote no manifest at the repository's root.");
        }

        try
        {
            await Shell.RunAsync("dotnet", ["tool", pinned is null ? "install" : "update", "--local", "KeyBump", "--version", release], root).ConfigureAwait(false);
        }
        catch (KeyBumpException ex)
        {
            if (created)
            {
                File.Delete(Path.Combine(root, manifest));
            }

            throw new KeyBumpException($"Couldn't pin KeyBump {release}, so nothing was written: {ex.Message}", ex);
        }

        return pinned is null ? $"  pinned   KeyBump {release} in {manifest}" : $"  updated  KeyBump {pinned} to {release} in {manifest}";
    }

    private static readonly string[] Manifests = [".config/dotnet-tools.json", "dotnet-tools.json"];

    private static string? Manifest(string root) => Manifests.FirstOrDefault(p => File.Exists(Path.Combine(root, p)));

    private static string? Pinned(string root, string manifest)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, manifest)));
            return document.RootElement.TryGetProperty("tools", out var tools)
                && tools.EnumerateObject().FirstOrDefault(t => t.Name.Equals("keybump", StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.Object } tool
                && tool.Value.TryGetProperty("version", out var version)
                    ? version.GetString()
                    : null;
        }
        catch (JsonException ex)
        {
            throw new KeyBumpException($"{manifest} isn't valid JSON: {ex.Message}", ex);
        }
    }

    private static async Task<List<string>> NotesAsync(string root, ToolIdentity identity, string? keptPublish)
    {
        var notes = new List<string>();
        Config config;
        try
        {
            config = Config.Load(root);
        }
        catch (KeyBumpException ex)
        {
            notes.Add($"{ex.Message} (init --force writes the defaults.)");
            config = Config.Default;
        }

        var changelog = Path.Combine(root, config.Changelog);
        var text = File.Exists(changelog) ? await File.ReadAllTextAsync(changelog).ConfigureAwait(false) : null;
        if (text is not null && Changelog.HasUnreleased(text))
        {
            notes.Add($"{config.Changelog} has an Unreleased section: move its notes into a change (dotnet keybump add) and delete the heading. Nothing releases while it's there.");
        }

        if (Changelog.Latest(text) is not { } latest)
        {
            notes.Add($"{config.Changelog} has no release yet: name the first one, dotnet keybump release 0.1.0 --summary \"...\".");
        }
        else if ((await Git.TagsAsync(root).ConfigureAwait(false)).Contains($"v{latest}"))
        {
            notes.Add($"The newest release is {latest}, tagged v{latest}: the next one bumps from it.");
        }
        else
        {
            notes.Add($"The newest release is {latest}, and v{latest} isn't tagged: tag its commit if it's already published, or the first run publishes it.");
        }

        if (config.Sections.Contains(Config.PackagesSection, StringComparer.Ordinal) && config.Packages is null)
        {
            try
            {
                var packages = await Packages.ResolveAsync(root, config).ConfigureAwait(false);
                notes.Add(packages.Count > 0
                    ? $"Packages, one section each: {string.Join(", ", packages)}."
                    : "No packable project found: set IsPackable, or \"packages\" in .keybump/config.json.");
            }
            catch (KeyBumpException ex)
            {
                notes.Add(ex.Message);
            }
        }

        if (keptPublish is not null && !keptPublish.Contains("/actions/publish@", StringComparison.Ordinal))
        {
            notes.Add("publish.yml was there already and is kept: move its packing into the KeyBump actions (README, Releasing in CI), keeping the file's name, which nuget.org Trusted Publishing is bound to.");
        }

        if (identity.Release is null)
        {
            notes.Add("The workflows use the actions at main, since this KeyBump isn't a release: pin them to a release tag.");
        }

        notes.Add("GitHub: Settings → Actions → General → allow GitHub Actions to create and approve pull requests.");
        notes.Add("nuget.org: a Trusted Publishing policy for this repository, publish.yml and the nuget environment, and the NUGET_USER variable.");
        return notes;
    }

    private const string ConfigJson = """
        {
          // Every key is optional; these are the defaults. https://github.com/rkingon/dotnet-keybump#configuration
          "sections": ["Upgrading", "@packages", "Docs", "Decisions"],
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
