using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KeyBump;

internal static partial class CliApp
{
    private const string Usage = """
        Usage:
          keybump init [--force] [--no-tool] [--branch <name>]
                                                   Set a repository up: .keybump/, the tool pinned in its manifest, and
                                                   the check and publish workflows. Keeps what's there unless forced.
          keybump add [slug] [--bump major|minor|patch]
                                                   Write .keybump/<slug>.md for a change (slug defaults to the
                                                   branch, bump to patch).
          keybump check [--base <ref>]             Validate every change; with --base, also require that a change
                                                touching a watched path adds one (or adds a release).
          keybump release [<version> | --pre <id>] (--summary <text> | --summary-file <path> | --summary-from <ref> | --draft)
                          [--date yyyy-MM-dd] [--dry-run]
                                                Merge every change into the changelog, and delete them. Without a
                                                version, the last release plus the largest bump; --pre keeps it a
                                                prerelease (2.0.0-alpha.3 → 2.0.0-alpha.4). --draft leaves the
                                                opening paragraph for a person, and check fails until it's written.
          keybump latest [--notes [--link-base <url>] | --commit]
                                                   Print the newest release's version, its entry, or the commit
                                                   where it was complete on main.
          keybump notes <version> [--link-base <url>]
                                                   Print a release's entry (from the archive too); --link-base makes
                                                   its links absolute, {version} filled in.
          keybump plan [--base <branch>]           Print pending=true|false and releases=<json>, as GitHub output lines,
                                                   decided from <branch>'s fetched tip (else HEAD).
          keybump release-pr [--base <branch>] [--branch keybump/release]
                                                   Draft the release from <branch>'s tip and open or update its pull request
                                                   (GitHub, GH_TOKEN); close it when nothing is left to release.
          keybump publish [--base <branch>] [--pack <shell>] [--configuration Release] [--source <feed>] [--link-base <url>]
                                                   Publish each untagged release from its own commit: check, pack, verify,
                                                   push (NUGET_API_KEY), then tag and create its GitHub release.
          keybump unpublished [--json]             Print each release after the newest tagged v<version>, oldest
                                                   first, with the commit to publish it from.
          keybump packages                         Print the packages, in the order their sections render.
        """;

    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "dry-run", "draft", "notes", "commit", "json", "force", "no-tool" };

    private static readonly string[] SummaryOptions = ["summary", "summary-file", "summary-from", "draft"];

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, string workingDirectory)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                await output.WriteLineAsync(Usage).ConfigureAwait(false);
                return args.Length == 0 ? 2 : 0;
            }

            var (positional, options) = Parse(args.AsSpan(1));
            var root = await Git.RootAsync(workingDirectory).ConfigureAwait(false);

            // Before the config is read: init is what repairs one.
            if (args[0] == "init")
            {
                None(positional);
                Only(options, "force", "no-tool", "branch");
                return await Init.RunAsync(root, options.ContainsKey("force"), !options.ContainsKey("no-tool"), options.GetValueOrDefault("branch"), ToolIdentity.Current, output).ConfigureAwait(false);
            }

            // Before the caller's config is read: these decide from a commit's own config, in trees of their own.
            if (args[0] is "release-pr" or "publish" or "plan")
            {
                return args[0] switch
                {
                    "release-pr" => await ReleasePrAsync(root, positional, options, output).ConfigureAwait(false),
                    "publish" => await PublishAsync(root, positional, options, output).ConfigureAwait(false),
                    _ => await PlanAsync(root, positional, options, output).ConfigureAwait(false),
                };
            }

            var config = Config.Load(root);
            return args[0] switch
            {
                "add" => await AddAsync(root, config, Single(positional, required: false), options, output).ConfigureAwait(false),
                "check" => await CheckAsync(root, config, positional, options, output, error).ConfigureAwait(false),
                "release" => await ReleaseAsync(root, config, Single(positional, required: false), options, output, error).ConfigureAwait(false),
                "packages" => await PackagesAsync(root, config, positional, options, output).ConfigureAwait(false),
                "latest" => await LatestAsync(root, config, positional, options, output).ConfigureAwait(false),
                "notes" => await NotesAsync(root, config, Single(positional, required: true)!, Only(options, "link-base").GetValueOrDefault("link-base"), output).ConfigureAwait(false),
                "unpublished" => await UnpublishedAsync(root, config, positional, options, output).ConfigureAwait(false),
                _ => throw new KeyBumpException($"Unknown command '{args[0]}'. Run keybump --help."),
            };
        }
        catch (KeyBumpException ex)
        {
            await error.WriteLineAsync($"keybump: {ex.Message}").ConfigureAwait(false);
            return 2;
        }
    }

    private static async Task<int> AddAsync(string root, Config config, string? slug, Dictionary<string, string> options, TextWriter output)
    {
        Only(options, "bump");
        var bump = Bump.Patch;
        if (options.TryGetValue("bump", out var bumpText) && !Versioning.TryParseBump(bumpText, out bump))
        {
            throw new KeyBumpException($"--bump '{bumpText}' isn't one: major, minor or patch.");
        }

        if (slug is not null && (!SlugPattern().IsMatch(slug) || ChangeFile.IsReserved(slug)))
        {
            throw new KeyBumpException($"'{slug}' can't be a change's name: lowercase letters, digits and hyphens, not readme or config.");
        }

        var directory = Path.Combine(root, ChangeFile.Directory);
        Directory.CreateDirectory(directory);
        var stem = slug ?? await DefaultSlugAsync(root).ConfigureAwait(false);
        var path = Path.Combine(directory, $"{stem}.md");
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(directory, $"{stem}-{n}.md");
        }

        await File.WriteAllTextAsync(path, Template(config, bump)).ConfigureAwait(false);
        await output.WriteLineAsync(Path.GetRelativePath(root, path).Replace('\\', '/')).ConfigureAwait(false);
        return 0;
    }

    private static async Task<string> DefaultSlugAsync(string root)
    {
        var branch = await Git.BranchAsync(root).ConfigureAwait(false);
        var slug = branch is null or "main" or "master" ? "" : NotSlug().Replace(branch.ToLowerInvariant(), "-").Trim('-');
        return slug.Length > 0 && !ChangeFile.IsReserved(slug)
            ? slug
            : $"change-{DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}";
    }

    private static string Template(Config config, Bump bump)
    {
        var sections = new StringBuilder();
        foreach (var section in config.Sections)
        {
            sections.Append(section switch
            {
                Config.PackagesSection => "  ## <Package>       one per package; `keybump packages` lists them\n",
                Config.Upgrading => "  ## Upgrading       what an app has to do (rendered as **Upgrading:**)\n",
                _ => $"  ## {section}\n",
            });
        }

        return $"""
            ---
            bump: {Versioning.Name(bump)}
            ---

            <!--
            bump: major (users have to change something{(config.InitialDevelopment ? "; below 1.0 it moves the version like a minor" : "")}),
            minor (something new), or patch (a fix). The release takes the largest.

            One change: a `## <Section>` for each section it touches, with what changed written as it should read in the
            changelog. Write links relative to the changelog ({config.Changelog}), not to this file. No headings inside a
            section: lead with bold (**...:**) instead.

            Sections, in the order they're released:
            {sections.ToString().TrimEnd()}

            For example:

            ## Upgrading
            - **`Thing.Old` is gone:** call `Thing.New`.

            ## MyPackage
            - **`Thing.New`:** what it does ([guide](docs/thing.md#new)).
            -->

            """;
    }

    private static async Task<int> CheckAsync(string root, Config config, List<string> positional, Dictionary<string, string> options, TextWriter output, TextWriter error)
    {
        None(positional);
        Only(options, "base");
        var (changes, errors) = await ReadAsync(root, config).ConfigureAwait(false);
        if (await ReadChangelogAsync(root, config).ConfigureAwait(false) is { } changelog && Changelog.HasDraft(changelog))
        {
            errors.Add($"{config.Changelog}: a release's opening paragraph is still \"{Changelog.Draft}\": write what the release is.");
        }

        if (options.TryGetValue("base", out var baseRef))
        {
            errors.AddRange(await AccountedForAsync(root, config, baseRef).ConfigureAwait(false));
        }

        if (errors.Count > 0)
        {
            await Report(errors, error).ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync($"keybump: {Count(changes.Count)} ok.").ConfigureAwait(false);
        return 0;
    }

    private static async Task<List<string>> AccountedForAsync(string root, Config config, string baseRef)
    {
        var mergeBase = await Git.MergeBaseAsync(root, baseRef).ConfigureAwait(false);
        var changed = await Git.ChangesAsync(root, mergeBase).ConfigureAwait(false);
        var watch = config.Watch.Select(Glob.Compile).ToList();
        var watched = changed
            .Select(c => c.Path)
            .Where(p => !p.StartsWith(ChangeFile.Directory + "/", StringComparison.Ordinal) && p != config.Changelog)
            .Where(p => watch.Any(w => w.IsMatch(p)))
            .ToList();
        if (watched.Count == 0)
        {
            return [];
        }

        // Adding a change, editing one not yet released, or a revert deleting its own all describe the pull request.
        var described = changed.Any(c => c.Status is 'A' or 'M' or 'D'
            && c.Path.StartsWith(ChangeFile.Directory + "/", StringComparison.Ordinal)
            && c.Path.EndsWith(".md", StringComparison.Ordinal)
            && c.Path.IndexOf('/', ChangeFile.Directory.Length + 1) < 0
            && !ChangeFile.IsReserved(Path.GetFileNameWithoutExtension(c.Path)));
        if (described)
        {
            return [];
        }

        // A release branch adds its changes and consumes them, so its pull request adds a release instead.
        var before = Changelog.Releases(await Git.ShowAsync(root, mergeBase, config.Changelog).ConfigureAwait(false));
        var after = Changelog.Releases(await Git.ShowAsync(root, "HEAD", config.Changelog).ConfigureAwait(false), datedOnly: true);
        if (after.Except(before, StringComparer.OrdinalIgnoreCase).Any())
        {
            return [];
        }

        var shown = string.Join(", ", watched.Take(3)) + (watched.Count > 3 ? $" and {watched.Count - 3} more" : "");
        return [$"{shown} changed since {baseRef} with no change added to .keybump/: run `keybump add` and describe it."];
    }

    private static async Task<int> ReleaseAsync(string root, Config config, string? version, Dictionary<string, string> options, TextWriter output, TextWriter error)
    {
        Only(options, "summary", "summary-file", "summary-from", "draft", "date", "dry-run", "pre");
        var pre = options.GetValueOrDefault("pre");
        if (pre is not null && version is not null)
        {
            throw new KeyBumpException("Pass a version or --pre, not both: --pre is for a version KeyBump works out.");
        }

        // A named version is never a prerelease it didn't name; config's line holds only for one KeyBump works out.
        pre ??= version is null ? config.Pre : null;
        if (pre is not null && !PreId().IsMatch(pre))
        {
            throw new KeyBumpException($"Prerelease '{pre}' isn't one: letters, digits and hyphens, e.g. alpha or rc.");
        }

        if (version is not null && !Changelog.IsVersion(version))
        {
            throw new KeyBumpException($"'{version}' isn't a release version: SemVer 2.0 without a v or build metadata, e.g. 1.0.0 or 0.0.1-alpha.7.");
        }

        var dryRun = options.ContainsKey("dry-run");
        var given = SummaryOptions.Count(options.ContainsKey);
        var summary = given > 1 ? throw new KeyBumpException("Pass one of --summary, --summary-file, --summary-from and --draft.")
            : options.TryGetValue("summary", out var text) ? text
            : options.TryGetValue("summary-file", out var summaryFile) ? await ReadSummaryAsync(root, summaryFile).ConfigureAwait(false)
            : options.ContainsKey("draft") || options.ContainsKey("summary-from") ? Changelog.Draft
            : dryRun ? "(The release's opening paragraph: --summary, --summary-file, --summary-from or --draft.)"
            : throw new KeyBumpException("A release opens with what it is: pass --summary <text> or --summary-file <path>, or --draft for a person to write it.");
        if (summary.Trim().Length == 0)
        {
            throw new KeyBumpException("The release's summary is empty.");
        }

        var date = options.TryGetValue("date", out var dateText)
            ? DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed
                : throw new KeyBumpException($"--date '{dateText}' isn't yyyy-MM-dd.")
            : DateOnly.FromDateTime(DateTime.Now);

        var (changes, errors) = await ReadAsync(root, config).ConfigureAwait(false);
        if (errors.Count > 0)
        {
            await Report(errors, error).ConfigureAwait(false);
            await error.WriteLineAsync("keybump: nothing released.").ConfigureAwait(false);
            return 1;
        }

        if (changes.Count == 0)
        {
            throw new KeyBumpException("No changes in .keybump/ to release.");
        }

        var changelogPath = Path.Combine(root, config.Changelog);
        var current = await ReadChangelogAsync(root, config).ConfigureAwait(false);
        if (current is not null && Changelog.HasUnreleased(current))
        {
            throw new KeyBumpException($"{config.Changelog} has an Unreleased section: move its notes into a change (keybump add) and remove the heading, once.");
        }

        if (current is not null && Changelog.HasDraft(current))
        {
            throw new KeyBumpException($"{config.Changelog} has a draft release still to write (\"{Changelog.Draft}\"): write it before releasing again.");
        }

        if (options.TryGetValue("summary-from", out var summaryRef))
        {
            summary = await SummaryFromAsync(root, config, summaryRef, current).ConfigureAwait(false);
        }

        var how = "";
        if (version is null)
        {
            var unbumped = changes.Where(c => c.Bump is null).Select(c => c.RelativePath).ToList();
            if (unbumped.Count > 0)
            {
                throw new KeyBumpException($"KeyBump works out the version from every change's bump, and these have none: {string.Join(", ", unbumped)}. Give them one, or name the version.");
            }

            var latest = Changelog.Latest(current)
                ?? throw new KeyBumpException($"{config.Changelog} has no release to bump from: name the first version.");
            var bump = changes.Max(c => c.Bump!.Value);
            var effective = Versioning.Effective(latest, bump, config.InitialDevelopment);
            version = Versioning.Next(latest, effective, pre);
            how = effective == bump ? $" ({Versioning.Name(bump)} from {latest})" : $" (major as minor below 1.0, from {latest})";
        }

        if (Changelog.Releases(current).Contains(version) || Archive.Versions(root, config.Archive).Contains(version, StringComparer.OrdinalIgnoreCase))
        {
            throw new KeyBumpException($"{config.Changelog} already has {version}.");
        }

        var order = await OrderAsync(root, config).ConfigureAwait(false);
        var release = Changelog.Render(version, date, summary, order, changes);
        var stamped = await Stamp.PlanAsync(root, config.Stamp, version).ConfigureAwait(false);
        var updated = Changelog.Insert(current, release);
        var archived = new List<(string Path, string Text)>();
        if (config.Archive is { } archive)
        {
            (updated, archived) = Archive.Apply(updated, archive, config.Changelog);
            if (archived.FirstOrDefault(a => File.Exists(Path.Combine(root, a.Path))) is { Path: { } taken })
            {
                throw new KeyBumpException($"{taken} already exists: the archive would overwrite it.");
            }
        }

        if (dryRun)
        {
            await output.WriteLineAsync($"keybump: {version}{how}, from {Count(changes.Count)}:\n").ConfigureAwait(false);
            await output.WriteAsync(release).ConfigureAwait(false);
            foreach (var (path, _) in stamped)
            {
                await output.WriteLineAsync($"\nkeybump: would stamp {path}").ConfigureAwait(false);
            }

            foreach (var (path, _) in archived)
            {
                await output.WriteLineAsync($"\nkeybump: would archive to {path}").ConfigureAwait(false);
            }

            return 0;
        }

        foreach (var (path, content) in stamped.Concat(archived))
        {
            await WriteAsync(Path.Combine(root, path), content).ConfigureAwait(false);
        }

        await WriteAsync(changelogPath, updated).ConfigureAwait(false);

        var left = new List<string>();
        foreach (var change in changes)
        {
            try
            {
                File.Delete(Path.Combine(root, change.RelativePath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add(change.RelativePath);
            }
        }

        if (left.Count > 0)
        {
            await error.WriteLineAsync($"keybump: {version} is written to {config.Changelog}, but these changes it released couldn't be deleted; delete them by hand, or the next release takes them again:").ConfigureAwait(false);
            foreach (var path in left)
            {
                await error.WriteLineAsync($"  {path}").ConfigureAwait(false);
            }

            return 1;
        }

        await output.WriteLineAsync($"keybump: {version}{how} written to {config.Changelog} from {Count(changes.Count)}"
            + (stamped.Count > 0 ? $", {stamped.Count} stamped" : "")
            + (archived.Count > 0 ? $", {archived.Count} archived" : "") + ".").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> LatestAsync(string root, Config config, List<string> positional, Dictionary<string, string> options, TextWriter output)
    {
        None(positional);
        Only(options, "notes", "link-base", "commit");
        if (options.ContainsKey("link-base") && !options.ContainsKey("notes"))
        {
            throw new KeyBumpException("--link-base goes with --notes.");
        }

        var changelog = await ReadChangelogAsync(root, config).ConfigureAwait(false);
        var latest = Changelog.Split(changelog ?? "").Entries.FirstOrDefault(e => e.Version is not null)?.Version
            ?? throw new KeyBumpException($"{config.Changelog} has no release yet.");
        if (options.ContainsKey("notes"))
        {
            return await NotesAsync(root, config, latest, options.GetValueOrDefault("link-base"), output).ConfigureAwait(false);
        }

        if (options.ContainsKey("commit"))
        {
            var release = (await History.ReleasesAsync(root, config).ConfigureAwait(false)).FirstOrDefault(r => string.Equals(r.Version, latest, StringComparison.OrdinalIgnoreCase))
                ?? throw new KeyBumpException($"{latest} isn't complete on main yet: it's a draft, or not committed.");
            await output.WriteLineAsync(release.Commit).ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync(latest).ConfigureAwait(false);
        return 0;
    }

    /// <summary>A release's entry, from the changelog or its archive, its links made absolute when asked.</summary>
    internal static async Task<int> NotesAsync(string root, Config config, string version, string? linkBase, TextWriter output)
    {
        linkBase = linkBase?.Replace("{version}", version, StringComparison.Ordinal);
        if (linkBase is not null && !linkBase.EndsWith('/'))
        {
            throw new KeyBumpException("--link-base ends in /, e.g. https://github.com/owner/repo/blob/v{version}/.");
        }

        var changelog = await ReadChangelogAsync(root, config).ConfigureAwait(false);
        var from = Path.GetDirectoryName(config.Changelog) ?? "";
        var entry = Changelog.Split(changelog ?? "").Entries.FirstOrDefault(e => string.Equals(e.Version, version, StringComparison.OrdinalIgnoreCase))?.Text;
        if (entry is null && config.Archive is { } archive && File.Exists(Path.Combine(root, archive.Directory, $"{version}.md")))
        {
            entry = await File.ReadAllTextAsync(Path.Combine(root, archive.Directory, $"{version}.md")).ConfigureAwait(false);
            from = archive.Directory;
        }

        if (entry is null)
        {
            throw new KeyBumpException($"{version} isn't in {config.Changelog}" + (config.Archive is null ? "." : " or its archive."));
        }

        await output.WriteLineAsync((linkBase is null ? entry : Links.Absolute(entry, linkBase, from)).Trim()).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// What a workflow decides on, as GitHub output lines: whether changes wait, and what's unpublished. With --base, from
    /// that branch's fetched tip and origin's tags, as release-pr and publish decide, so a plan for an old event doesn't
    /// see old history; without, from HEAD and this checkout's tags, as committed.
    /// </summary>
    private static async Task<int> PlanAsync(string root, List<string> positional, Dictionary<string, string> options, TextWriter output)
    {
        None(positional);
        Only(options, "base");
        var target = options.GetValueOrDefault("base");
        var tip = target is null ? "HEAD" : await Git.FetchBranchAsync(root, target).ConfigureAwait(false);
        if (!await Git.ResolvesAsync(root, tip).ConfigureAwait(false))
        {
            await output.WriteLineAsync("pending=false").ConfigureAwait(false);
            await output.WriteLineAsync("releases=[]").ConfigureAwait(false);
            return 0;
        }

        var config = await Config.AtAsync(root, tip).ConfigureAwait(false);
        var tags = target is null ? null : await Git.RemoteTagsAsync(root).ConfigureAwait(false);
        var releases = await History.UnpublishedAsync(root, config, tip, tags).ConfigureAwait(false);
        var pending = (await Git.FilesAsync(root, tip, ChangeFile.Directory).ConfigureAwait(false)).Any(ChangeFile.IsChange);
        await output.WriteLineAsync($"pending={(pending ? "true" : "false")}").ConfigureAwait(false);
        await output.WriteLineAsync($"releases={Json(releases)}").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ReleasePrAsync(string root, List<string> positional, Dictionary<string, string> options, TextWriter output)
    {
        None(positional);
        Only(options, "branch", "base");
        var (github, site) = InActions(root);
        return await ReleasePr.RunAsync(root, options.GetValueOrDefault("branch", "keybump/release"), BaseOf(options), github, site, output).ConfigureAwait(false);
    }

    private static async Task<int> PublishAsync(string root, List<string> positional, Dictionary<string, string> options, TextWriter output)
    {
        None(positional);
        Only(options, "base", "pack", "configuration", "source", "link-base");
        var (github, site) = InActions(root);
        var settings = new Publish.Settings(
            BaseOf(options),
            options.GetValueOrDefault("pack"),
            options.GetValueOrDefault("configuration", "Release"),
            options.GetValueOrDefault("source", "https://api.nuget.org/v3/index.json"),
            options.GetValueOrDefault("link-base", $"{site}/blob/v{{version}}/"),
            Environment.GetEnvironmentVariable("NUGET_API_KEY"));

        // Held by what pushes and tags, and gone from this process's environment, so nothing publish starts once it has
        // found the repository (MSBuild, git, the pack, and whatever the repository's build and tests load) inherits them.
        foreach (var credential in Credentials)
        {
            Environment.SetEnvironmentVariable(credential, null);
        }

        return await Publish.RunAsync(root, settings, github, output).ConfigureAwait(false);
    }

    /// <summary>The branch releases come from: --base, else the branch a GitHub Actions run is on.</summary>
    private static string BaseOf(Dictionary<string, string> options) =>
        options.GetValueOrDefault("base")
        ?? (Environment.GetEnvironmentVariable("GITHUB_REF_NAME") is { Length: > 0 } running ? running : throw new KeyBumpException("Pass --base <the branch releases come from>."));

    /// <summary>
    /// release-pr and publish push, tag and publish, so they run where that's their job: in GitHub Actions, for the
    /// repository Actions names.
    /// </summary>
    private static (GitHub GitHub, string Site) InActions(string root)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            throw new KeyBumpException("release-pr and publish run in GitHub Actions (GITHUB_ACTIONS=true): they push, tag and publish.");
        }

        return GitHubOf(root);
    }

    /// <summary>The repository on GitHub, as Actions names it, and its web address for links.</summary>
    private static (GitHub GitHub, string Site) GitHubOf(string root)
    {
        var repository = Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") is { Length: > 0 } named
            ? named
            : throw new KeyBumpException("GITHUB_REPOSITORY isn't set: the owner/name of the repository on GitHub (Actions sets it).");
        var server = Environment.GetEnvironmentVariable("GITHUB_SERVER_URL") is { Length: > 0 } url ? url : "https://github.com";
        var token = Environment.GetEnvironmentVariable("GH_TOKEN") is { Length: > 0 } gh ? gh : Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        return (new GitHub(root, repository, token), $"{server}/{repository}");
    }

    private static readonly string[] Credentials = ["NUGET_API_KEY", "GH_TOKEN", "GITHUB_TOKEN", "ACTIONS_ID_TOKEN_REQUEST_TOKEN", "ACTIONS_ID_TOKEN_REQUEST_URL"];

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static string Json(IReadOnlyList<History.Release> releases) => JsonSerializer.Serialize(releases, JsonOptions);

    private static async Task<int> UnpublishedAsync(string root, Config config, List<string> positional, Dictionary<string, string> options, TextWriter output)
    {
        None(positional);
        Only(options, "json");
        var releases = await History.UnpublishedAsync(root, config).ConfigureAwait(false);
        if (options.ContainsKey("json"))
        {
            await output.WriteLineAsync(Json(releases)).ConfigureAwait(false);
            return 0;
        }

        foreach (var release in releases)
        {
            await output.WriteLineAsync($"{release.Version} {release.Commit}").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// The opening paragraph written on <paramref name="reference"/>'s newest release, so a rebuilt release keeps what a
    /// person wrote; the draft where there's none to keep, or it belongs to a release already made.
    /// </summary>
    private static async Task<string> SummaryFromAsync(string root, Config config, string reference, string? current)
    {
        string? text = null;
        if (await Git.ResolvesAsync(root, reference).ConfigureAwait(false))
        {
            // The ref's own changelog, wherever its config put it: main may have moved it since.
            var theirs = await Git.ShowAsync(root, reference, $"{ChangeFile.Directory}/config.json").ConfigureAwait(false) is { } json ? Config.Parse(json) : Config.Default;
            text = await Git.ShowAsync(root, reference, theirs.Changelog).ConfigureAwait(false);
        }

        var entry = Changelog.Split(text ?? "").Entries.FirstOrDefault(e => e.Version is not null);
        if (entry is null
            || Changelog.Releases(current).Contains(entry.Version!)
            || Archive.Versions(root, config.Archive).Contains(entry.Version!, StringComparer.OrdinalIgnoreCase))
        {
            return Changelog.Draft;
        }

        var opening = Changelog.Opening(entry.Text);
        return opening.Length == 0 ? Changelog.Draft : opening;
    }

    private static async Task<string?> ReadChangelogAsync(string root, Config config)
    {
        var path = Path.Combine(root, config.Changelog);
        return File.Exists(path) ? await File.ReadAllTextAsync(path).ConfigureAwait(false) : null;
    }

    /// <summary>Written whole or not at all: a temp file beside it, then moved over it.</summary>
    private static async Task WriteAsync(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".keybump";
        await File.WriteAllTextAsync(temporary, content).ConfigureAwait(false);
        File.Move(temporary, path, overwrite: true);
    }

    private static async Task<string> ReadSummaryAsync(string root, string path)
    {
        var full = Path.Combine(root, path);
        return File.Exists(full) ? await File.ReadAllTextAsync(full).ConfigureAwait(false) : throw new KeyBumpException($"--summary-file '{path}' doesn't exist.");
    }

    private static async Task<int> PackagesAsync(string root, Config config, List<string> positional, Dictionary<string, string> options, TextWriter output)
    {
        None(positional);
        Only(options);
        foreach (var package in await Packages.ResolveAsync(root, config).ConfigureAwait(false))
        {
            await output.WriteLineAsync(package).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Every change, parsed and held to the configured sections.</summary>
    private static async Task<(List<ChangeFile> Changes, List<string> Errors)> ReadAsync(string root, Config config)
    {
        var errors = new List<string>();
        var changes = new List<ChangeFile>();
        foreach (var path in ChangeFile.Find(root))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            changes.Add(ChangeFile.Parse(relative, await File.ReadAllTextAsync(path).ConfigureAwait(false), errors));
        }

        if (changes.Count == 0)
        {
            return (changes, errors);
        }

        var from = Path.GetDirectoryName(Path.Combine(root, config.Changelog))!;
        foreach (var path in ChangeFile.Find(root))
        {
            foreach (var (line, target) in Links.Relative(await File.ReadAllTextAsync(path).ConfigureAwait(false)))
            {
                var resolved = Path.GetFullPath(Path.Combine(from, Links.PathOf(target)));
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                {
                    errors.Add($"{Path.GetRelativePath(root, path).Replace('\\', '/')}:{line}: \"{target}\" leads nowhere: links are relative to {config.Changelog}.");
                }
            }
        }

        var allowed = await OrderAsync(root, config).ConfigureAwait(false);
        foreach (var change in changes)
        {
            foreach (var section in change.Sections.Where(s => !allowed.Contains(s.Name, StringComparer.Ordinal)))
            {
                var near = allowed.FirstOrDefault(a => Squash(a) == Squash(section.Name));
                errors.Add($"{change.RelativePath}:{section.Line}: \"{section.Name}\" isn't a section"
                    + (near is null ? "" : $"; did you mean \"{near}\"?")
                    + $" Sections: {string.Join(", ", allowed)}.");
            }
        }

        return (changes, errors);
    }

    /// <summary>The sections in release order, the packages in the solution's.</summary>
    private static async Task<IReadOnlyList<string>> OrderAsync(string root, Config config)
    {
        var order = new List<string>();
        foreach (var section in config.Sections)
        {
            order.AddRange(section == Config.PackagesSection ? await Packages.ResolveAsync(root, config).ConfigureAwait(false) : [section]);
        }

        return [.. order.Distinct(StringComparer.Ordinal)];
    }

    private static string Squash(string name) => NotSlug().Replace(name.ToLowerInvariant(), "");

    private static string Count(int changes) => changes == 1 ? "1 change" : $"{changes} changes";

    private static async Task Report(List<string> errors, TextWriter error)
    {
        foreach (var message in errors)
        {
            await error.WriteLineAsync($"keybump: {message}").ConfigureAwait(false);
        }
    }

    private static (List<string> Positional, Dictionary<string, string> Options) Parse(ReadOnlySpan<string> args)
    {
        var positional = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(args[i]);
                continue;
            }

            var name = args[i][2..];
            options[name] = Flags.Contains(name) ? "true"
                : i + 1 < args.Length ? args[++i]
                : throw new KeyBumpException($"--{name} needs a value.");
        }

        return (positional, options);
    }

    private static string? Single(List<string> positional, bool required) => positional.Count switch
    {
        0 when required => throw new KeyBumpException("Missing an argument. Run keybump --help."),
        0 => null,
        1 => positional[0],
        _ => throw new KeyBumpException($"Unexpected argument '{positional[1]}'."),
    };

    private static void None(List<string> positional)
    {
        if (positional.Count > 0)
        {
            throw new KeyBumpException($"Unexpected argument '{positional[0]}'.");
        }
    }

    private static Dictionary<string, string> Only(Dictionary<string, string> options, params string[] known) =>
        options.Keys.FirstOrDefault(k => !known.Contains(k, StringComparer.Ordinal)) is { } unknown
            ? throw new KeyBumpException($"Unknown option --{unknown}.")
            : options;

    [GeneratedRegex(@"\A[0-9A-Za-z-]*[A-Za-z-][0-9A-Za-z-]*\z")]
    private static partial Regex PreId();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]*\z")]
    private static partial Regex SlugPattern();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();
}
