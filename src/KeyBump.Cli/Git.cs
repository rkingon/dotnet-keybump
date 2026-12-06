namespace KeyBump;

internal static class Git
{
    public static async Task<string> RootAsync(string workingDirectory)
    {
        var (exitCode, output, _) = await Shell.TryRunAsync("git", ["rev-parse", "--show-toplevel"], workingDirectory).ConfigureAwait(false);
        return exitCode == 0 ? output.Trim() : throw new KeyBumpException("Not in a git repository: KeyBump reads and writes from the repository's root.");
    }

    /// <summary>The checked-out branch, or null when HEAD is detached.</summary>
    public static async Task<string?> BranchAsync(string root)
    {
        var (exitCode, output, _) = await Shell.TryRunAsync("git", ["symbolic-ref", "--short", "-q", "HEAD"], root).ConfigureAwait(false);
        return exitCode == 0 ? output.Trim() : null;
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

    /// <summary>A file's text at a commit, or null where it doesn't exist.</summary>
    public static async Task<string?> ShowAsync(string root, string commit, string path)
    {
        var (exitCode, output, _) = await Shell.TryRunAsync("git", ["show", $"{commit}:{path}"], root).ConfigureAwait(false);
        return exitCode == 0 ? output : null;
    }
}
