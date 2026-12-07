namespace KeyBump;

internal static class Git
{
    public static async Task<string> RootAsync(string workingDirectory)
    {
        var (exitCode, output, _) = await Shell.TryRunAsync("git", ["rev-parse", "--show-toplevel"], workingDirectory).ConfigureAwait(false);
        return exitCode == 0 ? Shell.Line(output) : throw new KeyBumpException("Not in a git repository: KeyBump reads and writes from the repository's root.");
    }

    /// <summary>The checked-out branch, or null when HEAD is detached.</summary>
    public static async Task<string?> BranchAsync(string root)
    {
        var (exitCode, output, _) = await Shell.TryRunAsync("git", ["symbolic-ref", "--short", "-q", "HEAD"], root).ConfigureAwait(false);
        return exitCode == 0 ? output.Trim() : null;
    }

    /// <summary>The branch releases come from: origin's default, else the checked-out branch, else main.</summary>
    /// <summary>The branch releases come from: what origin says is its default, else what this clone last heard, else the checkout's.</summary>
    public static async Task<(string Branch, string From)> DefaultBranchAsync(string root)
    {
        var (asked, symref, _) = await Shell.TryRunAsync("git", ["ls-remote", "--symref", "origin", "HEAD"], root).ConfigureAwait(false);
        var advertised = asked == 0
            ? symref.Split('\n').Select(l => l.Split('\t')).FirstOrDefault(p => p.Length == 2 && p[1] == "HEAD" && p[0].StartsWith("ref: refs/heads/", StringComparison.Ordinal))?[0]["ref: refs/heads/".Length..]
            : null;
        if (advertised is not null)
        {
            return (advertised, "origin's default");
        }

        var (cached, output, _) = await Shell.TryRunAsync("git", ["symbolic-ref", "--short", "-q", "refs/remotes/origin/HEAD"], root).ConfigureAwait(false);
        return cached == 0 && output.Trim().StartsWith("origin/", StringComparison.Ordinal) ? (output.Trim()["origin/".Length..], "origin's default as this clone last fetched it: origin didn't answer")
            : await BranchAsync(root).ConfigureAwait(false) is { } current ? (current, "the checked-out branch: origin's default is unknown")
            : ("main", "a guess: origin's default is unknown");
    }

    public static async Task<string> MergeBaseAsync(string root, string baseRef)
    {
        var (exitCode, output, error) = await Shell.TryRunAsync("git", ["merge-base", baseRef, "HEAD"], root).ConfigureAwait(false);
        return exitCode == 0
            ? output.Trim()
            : throw new KeyBumpException($"No merge base between {baseRef} and HEAD ({error.Trim()}): is {baseRef} fetched, with enough history (fetch-depth: 0)?");
    }

    /// <summary>The paths <paramref name="from"/>..HEAD changed, committed changes only, with git's status letter.</summary>
    public static async Task<IReadOnlyList<(char Status, string Path)>> ChangesAsync(string root, string from)
    {
        var output = await Shell.RunAsync("git", ["-c", "core.quotePath=false", "diff", "--name-status", "--no-renames", from, "HEAD"], root).ConfigureAwait(false);
        var changes = new List<(char, string)>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            changes.Add((line[0], line[(tab + 1)..]));
        }

        return changes;
    }

    /// <summary>A file's text at a commit, or null where the commit has no such file; any other failure throws.</summary>
    public static async Task<string?> ShowAsync(string root, string commit, string path)
    {
        var listed = await Shell.RunAsync("git", ["ls-tree", "--name-only", commit, "--", path], root).ConfigureAwait(false);
        return listed.Trim().Length == 0 ? null : await Shell.RunAsync("git", ["show", $"{commit}:{path}"], root).ConfigureAwait(false);
    }

    /// <summary>
    /// The commit <paramref name="branch"/> is at on origin, fetched: what a release decision is made from, whatever commit
    /// a run has checked out. Fetched through a ref of this run's own, so a concurrent run can't move it, and answered as
    /// a SHA, which nothing can. No tags come with it: origin's own tag list says what's published, and a local tag
    /// that disagrees with origin's would fail the fetch.
    /// </summary>
    public static async Task<string> FetchBranchAsync(string root, string branch)
    {
        await BranchNameAsync(root, branch).ConfigureAwait(false);
        var scratch = $"refs/keybump/{Guid.NewGuid():N}";
        try
        {
            await Shell.RunAsync("git", ["fetch", "-q", "--no-tags", "origin", $"+refs/heads/{branch}:{scratch}"], root).ConfigureAwait(false);
            return (await Shell.RunAsync("git", ["rev-parse", scratch], root).ConfigureAwait(false)).Trim();
        }
        finally
        {
            await Shell.TryRunAsync("git", ["update-ref", "-d", scratch], root).ConfigureAwait(false);
        }
    }

    public static async Task BranchNameAsync(string root, string branch)
    {
        var (exitCode, _, _) = await Shell.TryRunAsync("git", ["check-ref-format", "--branch", branch], root).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new KeyBumpException($"'{branch}' isn't a branch name.");
        }
    }

    /// <summary>The v-tags origin has, which decide what's published: one only this checkout has publishes nothing.</summary>
    public static async Task<HashSet<string>> RemoteTagsAsync(string root) =>
        new((await Shell.RunAsync("git", ["ls-remote", "--tags", "--refs", "origin", "refs/tags/v*"], root).ConfigureAwait(false))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Where(p => p.Length == 2).Select(p => p[1]["refs/tags/".Length..]), StringComparer.Ordinal);

    public static async Task<bool> ResolvesAsync(string root, string reference)
    {
        var (exitCode, _, _) = await Shell.TryRunAsync("git", ["rev-parse", "-q", "--verify", $"{reference}^{{commit}}"], root).ConfigureAwait(false);
        return exitCode == 0;
    }

    public static async Task<bool> IsShallowAsync(string root) =>
        (await Shell.RunAsync("git", ["rev-parse", "--is-shallow-repository"], root).ConfigureAwait(false)).Trim() == "true";

    /// <summary>
    /// The commits on <paramref name="tip"/>'s own line (first parents) that touched <paramref name="path"/>, oldest first, each with the path it had there (null where git
    /// names none): what a merged branch did lands as one, and a rename git detects is followed.
    /// </summary>
    public static async Task<IReadOnlyList<(string Commit, string? Path)>> MainlineAsync(string root, string tip, string path)
    {
        var (exitCode, output, error) = await Shell.TryRunAsync("git", ["-c", "core.quotePath=false", "log", "--first-parent", "--follow", "--format=%x00%H", "--name-only", tip, "--", path], root).ConfigureAwait(false);
        if (exitCode != 0)
        {
            return error.Contains("does not have any commits", StringComparison.Ordinal) ? [] : throw new KeyBumpException($"`git log` failed: {error.Trim()}");
        }

        var commits = new List<(string, string?)>();
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = record.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            commits.Add((lines[0], lines.Length > 1 ? lines[^1] : null));
        }

        commits.Reverse();
        return commits;
    }

    /// <summary>The names of the files directly in a commit's directory.</summary>
    /// <summary>The names of the files (blobs, never directories) directly in a commit's directory.</summary>
    public static async Task<IReadOnlyList<string>> FilesAsync(string root, string commit, string directory) =>
        [.. (await EntriesAsync(root, commit, [directory.TrimEnd('/') + "/"]).ConfigureAwait(false)).Where(e => e.Type == "blob").Select(e => Path.GetFileName(e.Path))];

    /// <summary>Whether a commit's tree holds a submodule anywhere: a gitlink, with or without a .gitmodules.</summary>
    public static async Task<bool> HasSubmodulesAsync(string root, string commit) =>
        (await EntriesAsync(root, commit, ["-r"]).ConfigureAwait(false)).Any(e => e.Type == "commit");

    // NUL-delimited, so a name is read as it is, never as git quotes it for display.
    private static async Task<IEnumerable<(string Type, string Path)>> EntriesAsync(string root, string commit, string[] scope) =>
        (await Shell.RunAsync("git", ["ls-tree", "-z", .. scope.Where(s => s == "-r"), commit, "--", .. scope.Where(s => s != "-r")], root).ConfigureAwait(false))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('\t', 2)).Where(p => p.Length == 2).Select(p => (p[0].Split(' ')[1], p[1]));

    public static async Task<HashSet<string>> TagsAsync(string root) =>
        new((await Shell.RunAsync("git", ["tag", "-l", "v*"], root).ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
}
