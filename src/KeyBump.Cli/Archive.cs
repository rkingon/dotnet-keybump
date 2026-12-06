namespace KeyBump;

internal static class Archive
{
    /// <summary>The changelog keeping its newest <c>Keep</c> releases, and each older one as its own file.</summary>
    public static (string Changelog, List<(string Path, string Text)> Moved) Apply(string text, ArchiveRule rule, string changelogPath)
    {
        var (preamble, entries) = KeyBump.Changelog.Split(text);
        var kept = new List<string> { preamble };
        var moved = new List<(string, string)>();
        var releases = 0;
        foreach (var entry in entries)
        {
            if (entry.Version is null || releases++ < rule.Keep)
            {
                kept.Add(entry.Text);
            }
            else
            {
                var from = Path.GetDirectoryName(changelogPath) ?? "";
                moved.Add(($"{rule.Directory}/{entry.Version}.md", Links.Rewrite(entry.Text, t => Rebase(t, from, rule.Directory)).TrimEnd() + "\n"));
            }
        }

        return (string.Join('\n', kept).TrimEnd() + "\n", moved);
    }

    /// <summary>The versions already archived, from the archive's file names.</summary>
    public static IEnumerable<string> Versions(string root, ArchiveRule? rule)
    {
        var directory = rule is null ? null : Path.Combine(root, rule.Directory);
        return directory is not null && Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.md").Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(KeyBump.Changelog.IsVersion)
            : [];
    }

    /// <summary>A target written relative to <paramref name="from"/>, as it reads from <paramref name="to"/>.</summary>
    private static string Rebase(string target, string from, string to)
    {
        var (path, suffix) = Links.Cut(target);
        return path.Length > 0 && Links.RepoPath(from, path) is { } repoPath ? Links.From(to, repoPath) + suffix : target;
    }
}
