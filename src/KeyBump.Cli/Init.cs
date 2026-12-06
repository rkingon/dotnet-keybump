using System.Reflection;

namespace KeyBump;

/// <summary>
/// Sets a repository up for KeyBump: its config, the tool pinned in the manifest, and the two workflows. What's there
/// already is kept unless forced; what needs a person (the changelog, GitHub and nuget.org settings) is said, not done.
/// </summary>
internal static class Init
{
    public static async Task<int> RunAsync(string root, bool force, bool tool, TextWriter output)
    {
        var version = Version();
        var lines = new List<string>();

        async Task WriteAsync(string path, string content, string what)
        {
            var full = Path.Combine(root, path);
            if (File.Exists(full) && !force)
            {
                lines.Add($"  kept     {path} ({what}; --force rewrites it)");
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, content).ConfigureAwait(false);
            lines.Add($"  wrote    {path} ({what})");
        }

        await WriteAsync($"{ChangeFile.Directory}/config.json", ConfigJson, "every key optional, these are the defaults").ConfigureAwait(false);
        await WriteAsync($"{ChangeFile.Directory}/README.md", Readme, "for whoever opens the folder").ConfigureAwait(false);

        var publishPath = Path.Combine(root, ".github", "workflows", "publish.yml");
        var hadPublish = File.Exists(publishPath);
        await WriteAsync(".github/workflows/keybump.yml", CheckWorkflow, "checks each pull request's changes").ConfigureAwait(false);
        await WriteAsync(".github/workflows/publish.yml", PublishWorkflow(version.Ref), "release pull request and publishing").ConfigureAwait(false);

        if (tool)
        {
            lines.Add(await PinAsync(root, version.Release).ConfigureAwait(false));
        }

        await output.WriteLineAsync("keybump: set up").ConfigureAwait(false);
        foreach (var line in lines)
        {
            await output.WriteLineAsync(line).ConfigureAwait(false);
        }

        var notes = await NotesAsync(root, Config.Load(root), hadPublish && !force, version).ConfigureAwait(false);
        await output.WriteLineAsync("\nStill to do:").ConfigureAwait(false);
        foreach (var note in notes)
        {
            await output.WriteLineAsync($"  - {note}").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>This KeyBump's version, and the ref its actions are pinned to: a release names itself, a build its source.</summary>
    private static (string? Release, string Ref) Version()
    {
        var informational = typeof(Init).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var version = informational.Split('+')[0];
        var released = Changelog.IsVersion(version) && !version.Contains("-dev", StringComparison.Ordinal) && !version.Contains("-ci", StringComparison.Ordinal);
        return released ? (version, $"v{version}") : (null, "main");
    }

    private static async Task<string> PinAsync(string root, string? release)
    {
        if (release is null)
        {
            return "  skipped  the tool manifest (this KeyBump is a local build: install a release with dotnet tool install --local KeyBump)";
        }

        var listed = await Shell.TryRunAsync("dotnet", ["tool", "list", "--local"], root).ConfigureAwait(false);
        if (listed.ExitCode == 0 && listed.Output.Split('\n').Any(l => l.StartsWith("keybump ", StringComparison.OrdinalIgnoreCase)))
        {
            return "  kept     the tool manifest's KeyBump";
        }

        if (!File.Exists(Path.Combine(root, "dotnet-tools.json")) && !File.Exists(Path.Combine(root, ".config", "dotnet-tools.json")))
        {
            await Shell.RunAsync("dotnet", ["new", "tool-manifest"], root).ConfigureAwait(false);
        }

        await Shell.RunAsync("dotnet", ["tool", "install", "--local", "KeyBump", "--version", release], root).ConfigureAwait(false);
        return $"  pinned   KeyBump {release} in the tool manifest";
    }

    private static async Task<List<string>> NotesAsync(string root, Config config, bool keptPublish, (string? Release, string Ref) version)
    {
        var notes = new List<string>();
        var changelog = Path.Combine(root, config.Changelog);
        var text = File.Exists(changelog) ? await File.ReadAllTextAsync(changelog).ConfigureAwait(false) : null;
        if (text is not null && Changelog.HasUnreleased(text))
        {
            notes.Add($"{config.Changelog} has an Unreleased section: move its notes into a change (dotnet keybump add) and delete the heading. Nothing releases while it's there.");
        }

        notes.Add(Changelog.Latest(text) is { } latest
            ? $"The newest release KeyBump reads is {latest}: the next one bumps from it. Tag it v{latest} if it isn't, so it isn't published again."
            : $"{config.Changelog} has no release yet: name the first one, dotnet keybump release 0.1.0 --summary \"...\".");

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

        if (keptPublish)
        {
            notes.Add("publish.yml was there already and is kept: move its packing into the KeyBump actions (README, Releasing in CI), keeping the file's name, which nuget.org Trusted Publishing is bound to.");
        }

        if (version.Release is null)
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

    private const string CheckWorkflow = """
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
                  global-json-file: global.json
              - run: dotnet tool restore
              - run: dotnet keybump check
              - if: ${{ !contains(github.event.pull_request.labels.*.name, 'no-changelog') }}
                run: dotnet keybump check --base "origin/$BASE"
                env:
                  BASE: ${{ github.base_ref }}

        """;

    private static string PublishWorkflow(string actionRef) => $$$"""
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
                  global-json-file: global.json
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
                  global-json-file: global.json
              - uses: rkingon/dotnet-keybump/actions/release-pr@{{{actionRef}}}
                with:
                  github-token: ${{ secrets.KEYBUMP_TOKEN || github.token }}

          publish:
            needs: plan
            if: needs.plan.outputs.releases != '[]' && needs.plan.outputs.releases != ''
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
                  global-json-file: global.json
              - id: login
                uses: NuGet/login@v1
                with:
                  user: ${{ vars.NUGET_USER }}
              - uses: rkingon/dotnet-keybump/actions/publish@{{{actionRef}}}
                with:
                  releases: ${{ needs.plan.outputs.releases }}
                  nuget-api-key: ${{ steps.login.outputs.NUGET_API_KEY }}
                  pack: |
                    dotnet test -c Release
                    dotnet pack -c Release -p:Version="$VERSION" -o "$OUT"

        """;
}
