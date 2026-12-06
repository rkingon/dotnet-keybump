namespace KeyBump;

/// <summary>
/// Publishes each release not yet tagged, oldest first, each in a scratch worktree of the commit that made it: that
/// tree's check and notes, the caller's pack, exactly the packages that tree ships (and their symbols) verified, the push,
/// and last the tag and GitHub release, which is what says it's published. What's unpublished is decided from the base's
/// fetched tip and read afresh each run, so an old run can't decide for history it predates and a rerun resumes where
/// the last stopped. The first failure stops the rest.
/// </summary>
internal static class Publish
{
    public sealed record Settings(string Base, string Pack, string Configuration, string Source, string LinkBase, string? ApiKey);

    public static async Task<int> RunAsync(string root, Settings settings, GitHub github, TextWriter output)
    {
        var tip = await Git.FetchBranchAsync(root, settings.Base).ConfigureAwait(false);
        var releases = await History.UnpublishedAsync(root, await Config.AtAsync(root, tip).ConfigureAwait(false), tip).ConfigureAwait(false);
        if (releases.Count == 0)
        {
            await output.WriteLineAsync("keybump: every release is published.").ConfigureAwait(false);
            return 0;
        }

        if (string.IsNullOrEmpty(settings.ApiKey))
        {
            throw new KeyBumpException("NUGET_API_KEY is empty: set it to the key to push with (NuGet/login's output, for Trusted Publishing).");
        }

        foreach (var (version, commit) in releases)
        {
            await output.WriteLineAsync($"keybump: {version} from {commit}").ConfigureAwait(false);
            var tree = await Scratch.CheckOutAsync(root, commit).ConfigureAwait(false);
            await using var removed = tree.ConfigureAwait(false);
            var config = Config.Load(tree.Path);
            await ExpectAsync(CliApp.RunAsync(["check"], output, output, tree.Path), $"{version}'s tree doesn't pass check (above): nothing published.").ConfigureAwait(false);
            using var notes = new StringWriter { NewLine = "\n" };
            await ExpectAsync(CliApp.NotesAsync(tree.Path, config, version, settings.LinkBase, notes), $"{version} has no notes.").ConfigureAwait(false);

            var packed = Directory.CreateTempSubdirectory("keybump-packages-").FullName;
            try
            {
                var environment = new Dictionary<string, string> { ["VERSION"] = version, ["OUT"] = packed };
                await ExpectAsync(Shell.StreamAsync("bash", ["-euo", "pipefail", "-c", settings.Pack], tree.Path, environment, output), $"{version}'s pack failed (above): nothing published.").ConfigureAwait(false);
                var (packages, symbols) = await VerifyAsync(tree.Path, config, settings.Configuration, version, packed, output).ConfigureAwait(false);

                // Each file its own push, so a retry after a partial one sends what's missing: pushed together, a package
                // already on the feed would skip its symbols with it.
                foreach (var file in packages.Concat(symbols))
                {
                    await output.WriteLineAsync($"keybump: pushing {file}").ConfigureAwait(false);
                    string[] push = ["nuget", "push", Path.Combine(packed, file), "--api-key", settings.ApiKey, "--source", settings.Source, "--skip-duplicate"];
                    await ExpectAsync(Shell.StreamAsync("dotnet", symbols.Contains(file) ? push : [.. push, "--no-symbols"], tree.Path, new Dictionary<string, string>(), output),
                        $"{version}'s push of {file} failed (above): it isn't tagged, so the next run tries again.").ConfigureAwait(false);
                }
            }
            finally
            {
                Directory.Delete(packed, recursive: true);
            }

            await github.CreateReleaseAsync($"v{version}", commit, notes.ToString().Trim(), prerelease: version.Contains('-', StringComparison.Ordinal)).ConfigureAwait(false);
            await output.WriteLineAsync($"keybump: published v{version}.").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// Exactly what the tree ships, at this version: one package for each id it packs (config's list, or every project
    /// packable in the pack's configuration), nothing it doesn't, and each symbol package beside its own. A partial or
    /// mislabelled pack is refused before anything is pushed, since the tag would stop a rerun from finishing it.
    /// </summary>
    private static async Task<(List<string> Packages, List<string> Symbols)> VerifyAsync(string tree, Config config, string configuration, string version, string directory, TextWriter output)
    {
        var expected = (config.Packages ?? await Packages.ResolveAsync(tree, config, configuration).ConfigureAwait(false)).ToHashSet(StringComparer.OrdinalIgnoreCase);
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

        return ([.. packages.Select(p => p.File)], [.. read.Where(p => p.Symbols).Select(p => p.File)]);
    }

    private static async Task ExpectAsync(Task<int> run, string failure)
    {
        if (await run.ConfigureAwait(false) != 0)
        {
            throw new KeyBumpException(failure);
        }
    }
}
