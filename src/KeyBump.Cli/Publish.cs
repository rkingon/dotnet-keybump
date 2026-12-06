namespace KeyBump;

/// <summary>
/// Publishes each release not yet tagged, oldest first, from the commit that made it: that tree's check and notes, the
/// caller's pack, every package verified against what that tree ships, the push, and last the tag and GitHub release,
/// which is what says it's published. What's unpublished is read afresh each run, so a rerun resumes where the last
/// stopped; the first failure stops the rest.
/// </summary>
internal static class Publish
{
    public static async Task<int> RunAsync(string root, string pack, string source, string linkBase, string? apiKey, GitHub github, TextWriter output)
    {
        var releases = await History.UnpublishedAsync(root, Config.Load(root)).ConfigureAwait(false);
        if (releases.Count == 0)
        {
            await output.WriteLineAsync("keybump: every release is published.").ConfigureAwait(false);
            return 0;
        }

        if (string.IsNullOrEmpty(apiKey))
        {
            throw new KeyBumpException("NUGET_API_KEY is empty: set it to the key to push with (NuGet/login's output, for Trusted Publishing).");
        }

        foreach (var (version, commit) in releases)
        {
            await output.WriteLineAsync($"keybump: {version} from {commit}").ConfigureAwait(false);
            await Shell.RunAsync("git", ["checkout", "-q", "--force", commit], root).ConfigureAwait(false);
            await Shell.RunAsync("git", ["clean", "-qxdf"], root).ConfigureAwait(false);
            var config = Config.Load(root);

            await ExpectAsync(CliApp.RunAsync(["check"], output, output, root), $"{version}'s tree doesn't pass check (above): nothing published.").ConfigureAwait(false);
            using var notesWriter = new StringWriter { NewLine = "\n" };
            await ExpectAsync(CliApp.NotesAsync(root, config, version, linkBase, notesWriter), $"{version} has no notes.").ConfigureAwait(false);

            var outDirectory = Directory.CreateTempSubdirectory("keybump-packages-").FullName;
            try
            {
                var environment = new Dictionary<string, string> { ["VERSION"] = version, ["OUT"] = outDirectory };
                await ExpectAsync(Shell.StreamAsync("bash", ["-euo", "pipefail", "-c", pack], root, environment, output), $"{version}'s pack failed (above): nothing published.").ConfigureAwait(false);
                await VerifyAsync(root, config, version, outDirectory, output).ConfigureAwait(false);
                await ExpectAsync(Shell.StreamAsync("dotnet", ["nuget", "push", Path.Combine(outDirectory, "*.nupkg"), "--api-key", apiKey, "--source", source, "--skip-duplicate"], root, new Dictionary<string, string>(), output),
                    $"{version}'s push failed (above): it isn't tagged, so the next run tries again.").ConfigureAwait(false);
            }
            finally
            {
                Directory.Delete(outDirectory, recursive: true);
            }

            await github.CreateReleaseAsync($"v{version}", commit, notesWriter.ToString().Trim(), prerelease: version.Contains('-', StringComparison.Ordinal)).ConfigureAwait(false);
            await output.WriteLineAsync($"keybump: published v{version}.").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// Every package and symbol package is this version, and every package the tree ships is there: a partial or
    /// mislabelled pack is refused before anything is pushed, since the tag would stop a rerun from finishing it.
    /// </summary>
    private static async Task VerifyAsync(string root, Config config, string version, string directory, TextWriter output)
    {
        var packed = Packed.Read(directory);
        var problems = new List<string>();
        problems.AddRange(packed.Where(p => !string.Equals(p.Version, version, StringComparison.OrdinalIgnoreCase)).Select(p => $"{p.File} is {p.Id} {p.Version}, not {version}"));
        var packages = packed.Where(p => !p.Symbols).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        problems.AddRange(packed.Where(p => p.Symbols && !packages.Contains(p.Id)).Select(p => $"{p.File} has no package to go with"));
        if (packages.Count == 0)
        {
            problems.Add("pack left no .nupkg in $OUT");
        }

        if (config.Packages is not null || config.Sections.Contains(Config.PackagesSection, StringComparer.Ordinal))
        {
            var expected = await Packages.ResolveAsync(root, config).ConfigureAwait(false);
            problems.AddRange(expected.Where(id => !packages.Contains(id)).Select(id => $"{id} wasn't packed"));
        }

        if (problems.Count > 0)
        {
            throw new KeyBumpException($"{version} isn't published: {string.Join("; ", problems)}.");
        }

        foreach (var package in packed)
        {
            await output.WriteLineAsync($"keybump: {package.File}: {package.Id} {package.Version}").ConfigureAwait(false);
        }
    }

    private static async Task ExpectAsync(Task<int> run, string failure)
    {
        if (await run.ConfigureAwait(false) != 0)
        {
            throw new KeyBumpException(failure);
        }
    }
}
