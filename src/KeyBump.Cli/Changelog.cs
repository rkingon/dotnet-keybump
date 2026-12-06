using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace KeyBump;

internal static partial class Changelog
{
    /// <summary>Every release a changelog holds: each <c>##</c> heading's first token, brackets stripped, if it's a version.</summary>
    public static HashSet<string> Releases(string? text, bool datedOnly = false)
    {
        var releases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, line, kind) in Markdown.Walk(text ?? "").Lines)
        {
            if (kind == Markdown.Kind.Text
                && Markdown.Heading(line) is (2, var heading)
                && (!datedOnly || Dated(heading))
                && Identity(heading) is { } version)
            {
                releases.Add(version);
            }
        }

        return releases;
    }

    /// <summary>The newest release: the first <c>##</c> heading that names a version.</summary>
    public static string? Latest(string? text) =>
        Markdown.Walk(text ?? "").Lines
            .Where(l => l.Kind == Markdown.Kind.Text)
            .Select(l => Markdown.Heading(l.Line) is (2, var heading) ? Identity(heading) : null)
            .FirstOrDefault(v => v is not null);

    public static bool HasUnreleased(string text) =>
        Markdown.Walk(text).Lines.Any(l => l.Kind == Markdown.Kind.Text
            && Markdown.Heading(l.Line) is (2, var heading)
            && heading.Split(' ')[0].Trim('[', ']').Equals("Unreleased", StringComparison.OrdinalIgnoreCase));

    public static bool IsVersion(string version) => SemVer().IsMatch(version);

    public static string Render(string version, DateOnly date, string summary, IReadOnlyList<string> order, IReadOnlyList<ChangeFile> changes)
    {
        var release = new StringBuilder($"## {version} ({date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})\n\n{summary.Trim()}\n");
        foreach (var name in order)
        {
            var parts = changes.SelectMany(c => c.Sections).Where(s => s.Name == name).Select(s => s.Content).ToList();
            if (parts.Count == 0)
            {
                continue;
            }

            var body = new StringBuilder(parts[0]);
            foreach (var part in parts.Skip(1))
            {
                // Lists continue as one list; anything else is its own paragraph.
                var joined = IsListItem(body.ToString().Split('\n')[^1]) && IsListItem(part.Split('\n')[0]);
                body.Append(joined ? "\n" : "\n\n").Append(part);
            }

            release.Append(name == Config.Upgrading ? $"\n**{name}:**\n\n{body}\n" : $"\n### {name}\n{body}\n");
        }

        return release.ToString();
    }

    /// <summary>The changelog with <paramref name="release"/> above its newest release, its preamble kept.</summary>
    public static string Insert(string? text, string release)
    {
        if (text is null)
        {
            return $"# Changelog\n\n{release}";
        }

        var lines = Markdown.Walk(text).Lines;
        var first = lines.FirstOrDefault(l => l.Kind == Markdown.Kind.Text && Markdown.Heading(l.Line) is (2, _));
        if (first.Number == 0)
        {
            return $"{text.TrimEnd()}\n\n{release}";
        }

        var normalized = text.ReplaceLineEndings("\n");
        var offset = lines.Take(first.Number - 1).Sum(l => l.Line.Length + 1);
        return $"{normalized[..offset]}{release}\n{normalized[offset..]}";
    }

    private static string? Identity(string heading)
    {
        var token = heading.Split(' ', 2)[0].Trim('[', ']');
        var plus = token.IndexOf('+', StringComparison.Ordinal);
        token = plus < 0 ? token : token[..plus];
        return IsVersion(token) ? token : null;
    }

    private static bool Dated(string heading) =>
        DatedHeading().Match(heading) is { Success: true } match
        && DateOnly.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool IsListItem(string line) => ListItem().IsMatch(line);

    [GeneratedRegex(@"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-(0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*)(\.(0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*))*)?$")]
    private static partial Regex SemVer();

    [GeneratedRegex(@"^\S+ \((\d{4}-\d{2}-\d{2})\)$")]
    private static partial Regex DatedHeading();

    [GeneratedRegex(@"^\s*([-*+]|\d+[.)])\s")]
    private static partial Regex ListItem();
}
