using System.Text;
using System.Text.RegularExpressions;

namespace KeyBump;

/// <summary>Markdown's relative link targets (inline and reference), outside code fences and code spans.</summary>
internal static partial class Links
{
    public static IEnumerable<(int Line, string Target)> Relative(string text)
    {
        foreach (var (number, line, kind) in Markdown.Walk(text).Lines)
        {
            if (kind == Markdown.Kind.Text)
            {
                foreach (var target in Targets(line))
                {
                    yield return (number, line.Substring(target.Index, target.Length));
                }
            }
        }
    }

    /// <summary>The file or directory a relative target names, its anchor and query dropped and its escapes decoded.</summary>
    public static string PathOf(string target)
    {
        var end = target.IndexOfAny(['#', '?']);
        return Uri.UnescapeDataString(end < 0 ? target : target[..end]);
    }

    /// <summary>
    /// Every relative target made absolute under <paramref name="baseUrl"/>, read from <paramref name="from"/> (the
    /// changelog's directory): for notes read away from the repository, such as a GitHub release.
    /// </summary>
    public static string Absolute(string text, string baseUrl, string from) => Rewrite(text, target =>
    {
        var (path, suffix) = Cut(target);
        return RepoPath(from, path) is { } repoPath ? baseUrl + repoPath + suffix : target;
    });

    /// <summary>A target's path, and its anchor or query.</summary>
    public static (string Path, string Suffix) Cut(string target)
    {
        var split = target.IndexOfAny(['#', '?']);
        return split < 0 ? (target, "") : (target[..split], target[split..]);
    }

    /// <summary>
    /// A path written from <paramref name="from"/>, as it reads from the repository's root (a trailing / kept, the root
    /// itself empty), or null where it climbs out of the repository. Resolved against a stand-in, never the disk.
    /// </summary>
    public static string? RepoPath(string from, string path)
    {
        var full = Path.GetFullPath(Path.Combine(stand, from, path));
        if (full != stand && !full.StartsWith(stand + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }

        var relative = Path.GetRelativePath(stand, full).Replace('\\', '/');
        return relative == "." ? "" : relative + (path.EndsWith('/') ? "/" : "");
    }

    /// <summary>A repository path as it reads from the repository directory <paramref name="from"/>.</summary>
    public static string From(string from, string repoPath)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(Path.Combine(stand, from)), Path.GetFullPath(Path.Combine(stand, repoPath))).Replace('\\', '/');
        return relative + (repoPath.EndsWith('/') && !relative.EndsWith('/') ? "/" : "");
    }

    private static readonly string stand = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "keybump-root"));

    /// <summary>The text with every relative target passed through <paramref name="rewrite"/>.</summary>
    public static string Rewrite(string text, Func<string, string> rewrite)
    {
        var result = new StringBuilder();
        var lines = Markdown.Walk(text).Lines;
        for (var i = 0; i < lines.Count; i++)
        {
            var (_, line, kind) = lines[i];
            if (kind == Markdown.Kind.Text)
            {
                var rewritten = new StringBuilder(line);
                foreach (var target in Enumerable.Reverse(Targets(line)))
                {
                    rewritten.Remove(target.Index, target.Length).Insert(target.Index, rewrite(line.Substring(target.Index, target.Length)));
                }

                line = rewritten.ToString();
            }

            result.Append(line);
            if (i < lines.Count - 1)
            {
                result.Append('\n');
            }
        }

        return result.ToString();
    }

    private static List<(int Index, int Length)> Targets(string line)
    {
        // Code spans are blanked, not removed, so every match's position is still the line's.
        var masked = CodeSpan().Replace(line, m => new string(' ', m.Length));
        var targets = new List<(int, int)>();
        foreach (var match in Inline().Matches(masked).Concat(Reference().Matches(masked)))
        {
            var group = match.Groups["target"];
            if (IsRelative(group.Value))
            {
                targets.Add((group.Index, group.Length));
            }
        }

        return [.. targets.OrderBy(t => t.Item1)];
    }

    private static bool IsRelative(string target) =>
        target.Length > 0 && target[0] is not '#' and not '/' && !Scheme().IsMatch(target);

    [GeneratedRegex(@"`+[^`]*`+")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"\]\(\s*<?(?<target>[^)\s>]+)>?(?:\s+""[^""]*"")?\s*\)")]
    private static partial Regex Inline();

    [GeneratedRegex(@"^\s{0,3}\[[^\]]+\]:\s*<?(?<target>[^\s>]+)>?")]
    private static partial Regex Reference();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex Scheme();
}
