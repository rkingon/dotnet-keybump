namespace KeyBump;

/// <summary>
/// Publishes each release not yet tagged on origin, oldest first, each in a scratch worktree of the commit that made it:
/// that tree's check and notes, the packages it ships (settled before its pack runs), the pack, those packages and their
/// symbols verified, each pushed, and last the tag and GitHub release, which is what says it's published. What's
/// unpublished is decided from the base's fetched tip and origin's tags, afresh each run, so an old run can't decide for
/// history it predates and a rerun resumes where the last stopped. The first failure stops the rest.
/// </summary>
internal static class Publish
{
    /// <param name="Pack">The caller's pack; null packs the release's solution in <paramref name="Configuration"/>.</param>
    public sealed record Settings(string Base, string? Pack, string Configuration, string Source, string LinkBase, string? ApiKey);

    public static async Task<int> RunAsync(string root, Settings settings, GitHub github, TextWriter output)
    {
        await FeedAsync(root, settings.Source).ConfigureAwait(false);
        var tip = await Git.FetchBranchAsync(root, settings.Base).ConfigureAwait(false);
        var tags = await Git.RemoteTagsAsync(root).ConfigureAwait(false);
        var releases = await History.UnpublishedAsync(root, await Config.AtAsync(root, tip).ConfigureAwait(false), tip, tags).ConfigureAwait(false);
        if (releases.Count == 0)
        {
            await output.WriteLineAsync("keybump: every release is published.").ConfigureAwait(false);
            return 0;
        }

        if (string.IsNullOrEmpty(settings.ApiKey))
        {
            throw new KeyBumpException("NUGET_API_KEY is empty: set it to the key to push with (NuGet/login's output, for Trusted Publishing).");
        }

        foreach (var release in releases)
        {
            await PublishAsync(root, release, settings, settings.ApiKey, github, output).ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task PublishAsync(string root, History.Release release, Settings settings, string apiKey, GitHub github, TextWriter output)
    {
        var (version, commit) = (release.Version, release.Commit);
        await output.WriteLineAsync($"keybump: {version} from {commit}").ConfigureAwait(false);
        var tree = await Scratch.CheckOutAsync(root, commit).ConfigureAwait(false);
        await using var removed = tree.ConfigureAwait(false);
        if (await Git.HasSubmodulesAsync(root, commit).ConfigureAwait(false))
        {
            throw new KeyBumpException($"{version}'s tree has submodules, which publish doesn't check out: nothing published.");
        }

        var config = Config.Load(tree.Path);
        await ExpectAsync(CliApp.RunAsync(["check"], output, output, tree.Path), $"{version}'s tree doesn't pass check (above): nothing published.").ConfigureAwait(false);
        using var notes = new StringWriter { NewLine = "\n" };
        await ExpectAsync(CliApp.NotesAsync(tree.Path, config, version, settings.LinkBase, notes), $"{version} has no notes.").ConfigureAwait(false);

        // What ships is read from the tree as committed, before a pack could change what it says.
        var expected = config.Packages ?? await Packages.ResolveAsync(tree.Path, config, settings.Configuration, version).ConfigureAwait(false);
        if (expected.Count == 0)
        {
            throw new KeyBumpException($"{version} ships no package (none is packable in {settings.Configuration}, and config lists none): nothing published.");
        }

        // The solution this release packs, resolved from its own tree: a pack names it as $SOLUTION, never as it was named
        // when the workflow was written. None when config lists the packages and the tree has no single solution.
        var solution = TrySolution(tree.Path, config);
        var packed = Directory.CreateTempSubdirectory("keybump-packages-").FullName;
        try
        {
            var environment = new Dictionary<string, string> { ["VERSION"] = version, ["OUT"] = packed, ["SOLUTION"] = solution ?? "" };
            var pack = settings.Pack ?? DefaultPack(solution, settings.Configuration);
            await ExpectAsync(Shell.StreamAsync("bash", ["-euo", "pipefail", "-c", pack], tree.Path, environment, output), $"{version}'s pack failed (above): nothing published.").ConfigureAwait(false);
            foreach (var file in await VerifyAsync(expected, version, packed, output).ConfigureAwait(false))
            {
                // Each file on its own, so a retry after a partial push sends what's missing: pushed together, a package
                // already on the feed would skip its symbols with it.
                await output.WriteLineAsync($"keybump: pushing {file.File}").ConfigureAwait(false);
                string[] push = ["nuget", "push", Path.Combine(packed, file.File), "--api-key", apiKey, "--source", settings.Source, "--skip-duplicate"];
                await ExpectAsync(Shell.StreamAsync("dotnet", file.Symbols ? push : [.. push, "--no-symbols"], tree.Path, new Dictionary<string, string>(), output),
                    $"{version}'s push of {file.File} failed (above): it isn't tagged, so the next run tries again.").ConfigureAwait(false);
            }
        }
        finally
        {
            Directory.Delete(packed, recursive: true);
        }

        await github.CreateReleaseAsync($"v{version}", commit, notes.ToString().Trim(), prerelease: version.Contains('-', StringComparison.Ordinal)).ConfigureAwait(false);
        await output.WriteLineAsync($"keybump: published v{version}.").ConfigureAwait(false);
    }

    /// <summary>
    /// A feed a push can't lose: a URL, or a folder outside the repository by its absolute path, with no . or .. in it
    /// (which a link before them would resolve elsewhere). A name or a relative path would resolve in the scratch tree.
    /// </summary>
    private static async Task FeedAsync(string root, string source)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            return;
        }

        if (Path.IsPathFullyQualified(source) && !source.Split('/').Any(s => s is "." or ".."))
        {
            // Compared where the folders physically are, so neither a symlink nor a nested repository hides one inside.
            var feed = await PhysicalAsync(source).ConfigureAwait(false);
            var repository = await PhysicalAsync(root).ConfigureAwait(false);
            if (feed != repository && !feed.StartsWith(repository + "/", StringComparison.Ordinal))
            {
                return;
            }
        }

        throw new KeyBumpException($"--source '{source}' isn't a feed's URL or a folder outside the repository by its absolute path.");
    }

    private static string DefaultPack(string? solution, string configuration) =>
        $"dotnet pack {(solution is null ? "" : Quoted(solution) + " ")}-c {Quoted(configuration)} -p:Version=\"$VERSION\" -o \"$OUT\"";

    /// <summary>A path as the file system has it: its nearest existing folder's physical path, then the rest as written.</summary>
    private static async Task<string> PhysicalAsync(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('/');
        var existing = full;
        while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } parent)
        {
            existing = parent;
        }

        var physical = (await Shell.RunAsync("pwd", ["-P"], existing).ConfigureAwait(false)).TrimEnd('\n');
        return physical + full[existing.Length..];
    }

    private static string? TrySolution(string tree, Config config)
    {
        try
        {
            return Packages.SolutionOf(tree, config);
        }
        catch (KeyBumpException) when (config.Packages is not null && config.Solution is null)
        {
            return null;
        }
    }

    private static string Quoted(string value) => $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    /// <summary>
    /// Exactly what the tree ships, at this version: one package for each expected id and none other, each symbol package
    /// beside its own by name and identity. Returned in push order, packages first.
    /// </summary>
    private static async Task<List<Packed>> VerifyAsync(IReadOnlyList<string> expectedIds, string version, string directory, TextWriter output)
    {
        var expected = expectedIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var read = Packed.Read(directory);
        var packages = read.Where(p => !p.Symbols).ToList();
        var problems = new List<string>();
        problems.AddRange(read.Where(p => !string.Equals(p.Version, version, StringComparison.OrdinalIgnoreCase)).Select(p => $"{p.File} is {p.Id} {p.Version}, not {version}"));
        problems.AddRange(expected.Where(id => !packages.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))).Select(id => $"{id} wasn't packed"));
        problems.AddRange(packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => $"{g.Key} was packed {g.Count()} times"));
        problems.AddRange(packages.Where(p => !expected.Contains(p.Id)).Select(p => $"{p.File} is {p.Id}, which this commit doesn't ship"));
        foreach (var symbols in read.Where(p => p.Symbols))
        {
            var beside = packages.FirstOrDefault(p => string.Equals(Path.GetFileNameWithoutExtension(p.File), Path.GetFileNameWithoutExtension(symbols.File), StringComparison.OrdinalIgnoreCase));
            if (beside is null || !string.Equals(beside.Id, symbols.Id, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{symbols.File} isn't the symbols of a package beside it");
            }
        }

        if (problems.Count > 0)
        {
            throw new KeyBumpException($"{version} isn't published: {string.Join("; ", problems)}.");
        }

        foreach (var package in read)
        {
            await output.WriteLineAsync($"keybump: {package.File}: {package.Id} {package.Version}").ConfigureAwait(false);
        }

        return [.. packages, .. read.Where(p => p.Symbols)];
    }

    private static async Task ExpectAsync(Task<int> run, string failure)
    {
        if (await run.ConfigureAwait(false) != 0)
        {
            throw new KeyBumpException(failure);
        }
    }
}
