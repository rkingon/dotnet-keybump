namespace KeyBump;

/// <summary>
/// The release pull request: drafted in a scratch worktree of the base's fetched tip, its opening paragraph kept from the
/// branch it replaces, pushed only over the branch it read, and withdrawn when nothing is left to release. It touches only
/// a branch that's KeyBump's (an open release pull request comes from it, or its tip is a KeyBump release commit), reads
/// no history, and never touches the caller's checkout.
/// </summary>
internal static class ReleasePr
{
    private const string Bot = "github-actions[bot]";
    private const string BotEmail = "41898282+github-actions[bot]@users.noreply.github.com";
    private const string Trailer = "KeyBump-Release:";

    public static async Task<int> RunAsync(string root, string branch, string target, GitHub github, string site, TextWriter output)
    {
        if (branch == target)
        {
            throw new KeyBumpException($"The release branch can't be {target} itself: the release would land there before anyone reviewed it.");
        }

        await Git.BranchNameAsync(root, branch).ConfigureAwait(false);

        // Decided before anything is pushed: which pull request is the release's, if any.
        var open = await github.OpenPullRequestsAsync(branch, target).ConfigureAwait(false);
        if (open.Count > 1)
        {
            throw new KeyBumpException($"{open.Count} pull requests are open from {branch} into {target}: close all but one.");
        }

        for (var attempt = 1; ; attempt++)
        {
            var tip = await Git.FetchBranchAsync(root, target, tags: false).ConfigureAwait(false);
            var previous = await PreviousAsync(root, branch).ConfigureAwait(false);
            if (previous is not null && open.Count == 0 && !await OwnedAsync(root, previous).ConfigureAwait(false))
            {
                throw new KeyBumpException($"{branch} exists, but no release pull request comes from it and its tip isn't a KeyBump release: "
                    + "KeyBump leaves it alone. Name another --branch, or delete it.");
            }

            var tree = await Scratch.CheckOutAsync(root, tip).ConfigureAwait(false);
            await using var removed = tree.ConfigureAwait(false);
            if (ChangeFile.Find(tree.Path).Count == 0)
            {
                if (previous is not null && !await PushAsync(tree.Path, branch, previous, "").ConfigureAwait(false))
                {
                    await MovedAsync(branch, attempt, output).ConfigureAwait(false);
                    continue;
                }

                foreach (var number in open)
                {
                    await github.ClosePullRequestAsync(number, $"Nothing waits in .keybump/ on {target} anymore, so there's no release to make.").ConfigureAwait(false);
                    await output.WriteLineAsync($"keybump: closed #{number}: nothing left to release.").ConfigureAwait(false);
                }

                await output.WriteLineAsync($"keybump: nothing waits in .keybump/ on {target}: no release to draft.").ConfigureAwait(false);
                return 0;
            }

            string[] release = previous is null ? ["release", "--draft"] : ["release", "--summary-from", previous];
            if (await CliApp.RunAsync(release, output, output, tree.Path).ConfigureAwait(false) != 0)
            {
                throw new KeyBumpException("The release couldn't be drafted (above).");
            }

            var config = Config.Load(tree.Path);
            var version = Changelog.Latest(await File.ReadAllTextAsync(Path.Combine(tree.Path, config.Changelog)).ConfigureAwait(false))!;
            await Shell.RunAsync("git", ["add", "-A"], tree.Path).ConfigureAwait(false);
            await Shell.RunAsync("git", ["-c", $"user.name={Bot}", "-c", $"user.email={BotEmail}", "commit", "-q", "-m", $"Release {version}\n\n{Trailer} {version}"], tree.Path).ConfigureAwait(false);
            if (!await PushAsync(tree.Path, branch, previous, "HEAD").ConfigureAwait(false))
            {
                await MovedAsync(branch, attempt, output).ConfigureAwait(false);
                continue;
            }

            var head = (await Shell.RunAsync("git", ["rev-parse", "HEAD"], tree.Path).ConfigureAwait(false)).Trim();
            using var notes = new StringWriter { NewLine = "\n" };
            await CliApp.NotesAsync(tree.Path, config, version, $"{site}/blob/{head}/", notes).ConfigureAwait(false);
            var body = $"Write what the release is in the changelog, where it says `TODO(keybump)`, then merge: publishing tags `v{version}`. "
                + $"A push to {target} rebuilds this pull request and keeps what you wrote.\n\n---\n\n{notes.ToString().Trim()}";
            if (open.Count == 1)
            {
                await github.UpdatePullRequestAsync(open[0], target, $"Release {version}", body).ConfigureAwait(false);
                await output.WriteLineAsync($"keybump: updated #{open[0]}, Release {version}.").ConfigureAwait(false);
            }
            else
            {
                await github.CreatePullRequestAsync(branch, target, $"Release {version}", body).ConfigureAwait(false);
                await output.WriteLineAsync($"keybump: opened Release {version}.").ConfigureAwait(false);
            }

            return 0;
        }
    }

    private static async Task MovedAsync(string branch, int attempt, TextWriter output)
    {
        if (attempt == 3)
        {
            throw new KeyBumpException($"{branch} kept moving while it was rebuilt.");
        }

        await output.WriteLineAsync($"keybump: {branch} moved while it was rebuilt; again ({attempt} of 3).").ConfigureAwait(false);
    }

    /// <summary>The release branch's tip, fetched: its SHA is the lease and where a written summary is read. Null when there's none.</summary>
    private static async Task<string?> PreviousAsync(string root, string branch)
    {
        if (await RemoteAsync(root, branch).ConfigureAwait(false) is null)
        {
            return null;
        }

        try
        {
            return await Git.FetchBranchAsync(root, branch, tags: false).ConfigureAwait(false);
        }
        catch (KeyBumpException)
        {
            // Deleted between the two reads is no failure: there's simply none. Anything else is.
            if (await RemoteAsync(root, branch).ConfigureAwait(false) is null)
            {
                return null;
            }

            throw;
        }
    }

    private static async Task<bool> OwnedAsync(string root, string commit) =>
        (await Shell.RunAsync("git", ["log", "-1", "--format=%B", commit], root).ConfigureAwait(false))
            .Split('\n').Any(l => l.StartsWith(Trailer, StringComparison.Ordinal));

    /// <summary>The branch's SHA on origin, by its exact name (ls-remote matches a pattern's tail), or null.</summary>
    private static async Task<string?> RemoteAsync(string root, string branch)
    {
        var listed = await Shell.RunAsync("git", ["ls-remote", "origin", $"refs/heads/{branch}"], root).ConfigureAwait(false);
        return listed.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).FirstOrDefault(p => p.Length == 2 && p[1] == $"refs/heads/{branch}")?[0];
    }

    /// <summary>
    /// Pushes <paramref name="source"/> (empty deletes) over the lease. False when the branch moved meanwhile, which is
    /// read from the branch itself, not from git's wording; any other refusal throws.
    /// </summary>
    private static async Task<bool> PushAsync(string tree, string branch, string? lease, string source)
    {
        var (exitCode, _, error) = await Shell.TryRunAsync("git", ["push", "-q", $"--force-with-lease=refs/heads/{branch}:{lease}", "origin", $"{source}:refs/heads/{branch}"], tree).ConfigureAwait(false);
        return exitCode == 0
            || (await RemoteAsync(tree, branch).ConfigureAwait(false) != lease ? false : throw new KeyBumpException($"Couldn't push {branch}: {error.Trim()}"));
    }
}
