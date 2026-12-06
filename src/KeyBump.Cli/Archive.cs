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
        var split = target.IndexOfAny(['#', '?']);
        var (path, suffix) = split < 0 ? (target, "") : (target[..split], target[split..]);
        if (path.Length == 0)
        {
            return target;
        }

        // Rooted at a stand-in, so neither directory has to exist.
        var stand = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "keybump-root"));
        var rebased = Path.GetRelativePath(Path.GetFullPath(Path.Combine(stand, to)), Path.GetFullPath(Path.Combine(stand, from, path)))
            .Replace('\\', '/');
        return rebased + (path.EndsWith('/') && !rebased.EndsWith('/') ? "/" : "") + suffix;
    }
}
