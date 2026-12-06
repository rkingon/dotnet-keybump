namespace KeyBump;

/// <summary>
/// The release pull request: drafted from the base's current tip, its opening paragraph kept from the branch it
/// replaces, pushed only over the branch it read, and withdrawn when nothing is left to release. It reads no history.
/// </summary>
internal static class ReleasePr
{
    private const string Bot = "github-actions[bot]";
    private const string BotEmail = "41898282+github-actions[bot]@users.noreply.github.com";

    public static async Task<int> RunAsync(string root, string branch, string target, GitHub github, string linkRoot, TextWriter output)
    {
        if (branch == target)
        {
            throw new KeyBumpException($"The release branch can't be {target} itself: the release would land there before anyone reviewed it.");
        }

        await BranchNameAsync(root, branch).ConfigureAwait(false);
        await BranchNameAsync(root, target).ConfigureAwait(false);

        for (var attempt = 1; ; attempt++)
        {
            await Shell.RunAsync("git", ["fetch", "-q", "origin", $"+refs/heads/{target}:refs/keybump/base"], root).ConfigureAwait(false);
            var previous = await FetchPreviousAsync(root, branch).ConfigureAwait(false);
            await Shell.RunAsync("git", ["checkout", "-q", "--force", "--detach", "refs/keybump/base"], root).ConfigureAwait(false);
            await Shell.RunAsync("git", ["clean", "-qfd"], root).ConfigureAwait(false);

            var outcome = ChangeFile.Find(root).Count == 0
                ? await WithdrawAsync(root, branch, target, previous, github, output).ConfigureAwait(false)
                : await DraftAsync(root, branch, previous, output).ConfigureAwait(false);
            if (outcome is Outcome.Withdrawn)
            {
                return 0;
            }

            if (outcome is Outcome.Pushed)
            {
                break;
            }

            if (attempt == 3)
            {
                throw new KeyBumpException($"{branch} kept moving while it was rebuilt.");
            }

            await output.WriteLineAsync($"keybump: {branch} moved while it was rebuilt; again ({attempt} of 3).").ConfigureAwait(false);
        }

        var changelog = Config.Load(root).Changelog;
        var version = Changelog.Latest(await File.ReadAllTextAsync(Path.Combine(root, changelog)).ConfigureAwait(false))!;
        var head = (await Shell.RunAsync("git", ["rev-parse", "HEAD"], root).ConfigureAwait(false)).Trim();
        var notes = await CaptureAsync((o, e) => CliApp.NotesAsync(root, Config.Load(root), version, $"{linkRoot}/blob/{head}/", o)).ConfigureAwait(false);
        var body = $"Write what the release is in the changelog, where it says `TODO(keybump)`, then merge: publishing tags `v{version}`. "
            + $"A push to {target} rebuilds this pull request and keeps what you wrote.\n\n---\n\n{notes.Trim()}";

        var open = await github.OpenPullRequestsAsync(branch).ConfigureAwait(false);
        if (open.Count > 1)
        {
            throw new KeyBumpException($"{open.Count} pull requests are open from {branch}: close all but one.");
        }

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

    private enum Outcome
    {
        Pushed,
        Moved,
        Withdrawn,
    }

    /// <summary>The release branch as it is now, fetched; its SHA is the lease. Null when there's none.</summary>
    private static async Task<string?> FetchPreviousAsync(string root, string branch)
    {
        if (await RemoteAsync(root, branch).ConfigureAwait(false) is null)
        {
            return null;
        }

        var (exitCode, _, error) = await Shell.TryRunAsync("git", ["fetch", "-q", "origin", $"+refs/heads/{branch}:refs/keybump/previous"], root).ConfigureAwait(false);
        if (exitCode != 0)
        {
            // Deleted between the two reads is no failure: there's simply none. Anything else is.
            return await RemoteAsync(root, branch).ConfigureAwait(false) is null ? null : throw new KeyBumpException($"Couldn't fetch {branch}: {error.Trim()}");
        }

        return (await Shell.RunAsync("git", ["rev-parse", "refs/keybump/previous"], root).ConfigureAwait(false)).Trim();
    }

    /// <summary>The branch's SHA on origin, by its exact name (ls-remote matches a pattern's tail), or null.</summary>
    private static async Task<string?> RemoteAsync(string root, string branch)
    {
        var listed = await Shell.RunAsync("git", ["ls-remote", "origin", $"refs/heads/{branch}"], root).ConfigureAwait(false);
        return listed.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).FirstOrDefault(p => p.Length == 2 && p[1] == $"refs/heads/{branch}")?[0];
    }

    private static async Task<Outcome> DraftAsync(string root, string branch, string? previous, TextWriter output)
    {
        string[] release = previous is null ? ["release", "--draft"] : ["release", "--summary-from", "refs/keybump/previous"];
        var (exitCode, log) = await CaptureExitAsync((o, e) => CliApp.RunAsync(release, o, e, root)).ConfigureAwait(false);
        await output.WriteAsync(log).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new KeyBumpException("The release couldn't be drafted (above).");
        }

        await Shell.RunAsync("git", ["add", "-A"], root).ConfigureAwait(false);
        var version = Changelog.Latest(await File.ReadAllTextAsync(Path.Combine(root, Config.Load(root).Changelog)).ConfigureAwait(false));
        await Shell.RunAsync("git", ["-c", $"user.name={Bot}", "-c", $"user.email={BotEmail}", "commit", "-q", "-m", $"Release {version}"], root).ConfigureAwait(false);
        return await PushAsync(root, branch, previous, "HEAD").ConfigureAwait(false) ? Outcome.Pushed : Outcome.Moved;
    }

    /// <summary>
    /// Nothing waits on the base (the changes were reverted, or released): an open release pull request would publish
    /// what was withdrawn, so it's closed and its branch deleted, over the lease like any push.
    /// </summary>
    private static async Task<Outcome> WithdrawAsync(string root, string branch, string target, string? previous, GitHub github, TextWriter output)
    {
        if (previous is not null && !await PushAsync(root, branch, previous, "").ConfigureAwait(false))
        {
            return Outcome.Moved;
        }

        foreach (var number in await github.OpenPullRequestsAsync(branch).ConfigureAwait(false))
        {
            await github.ClosePullRequestAsync(number, $"Nothing waits in .keybump/ on {target} anymore, so there's no release to make.").ConfigureAwait(false);
            await output.WriteLineAsync($"keybump: closed #{number}: nothing left to release.").ConfigureAwait(false);
        }

        await output.WriteLineAsync($"keybump: nothing waits in .keybump/ on {target}: no release to draft.").ConfigureAwait(false);
        return Outcome.Withdrawn;
    }

    /// <summary>Pushes <paramref name="source"/> (empty deletes) over the lease; false when the branch moved meanwhile.</summary>
    private static async Task<bool> PushAsync(string root, string branch, string? lease, string source)
    {
        var (exitCode, _, error) = await Shell.TryRunAsync("git", ["push", "-q", $"--force-with-lease=refs/heads/{branch}:{lease}", "origin", $"{source}:refs/heads/{branch}"], root).ConfigureAwait(false);
        return exitCode == 0
            || (error.Contains("stale info", StringComparison.Ordinal) ? false : throw new KeyBumpException($"Couldn't push {branch}: {error.Trim()}"));
    }

    private static async Task BranchNameAsync(string root, string name)
    {
        var (exitCode, _, _) = await Shell.TryRunAsync("git", ["check-ref-format", "--branch", name], root).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new KeyBumpException($"'{name}' isn't a branch name.");
        }
    }

    private static async Task<string> CaptureAsync(Func<TextWriter, TextWriter, Task<int>> run)
    {
        var (exitCode, log) = await CaptureExitAsync(run).ConfigureAwait(false);
        return exitCode == 0 ? log : throw new KeyBumpException(log.Trim());
    }

    private static async Task<(int ExitCode, string Log)> CaptureExitAsync(Func<TextWriter, TextWriter, Task<int>> run)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        var exitCode = await run(writer, writer).ConfigureAwait(false);
        return (exitCode, writer.ToString());
    }
}
