using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace KeyBump;

internal static partial class Changelog
{
    /// <summary>A draft release's opening paragraph: <c>check</c> fails while one is left, so a draft never ships.</summary>
    public const string Draft = "TODO(keybump): what this release is.";

    public sealed record Entry(string? Version, string Text);

    /// <summary>The changelog cut at its <c>##</c> headings: what's above the first, and each release with its heading.</summary>
    public static (string Preamble, List<Entry> Entries) Split(string text)
    {
        var lines = Markdown.Walk(text).Lines;
        var starts = lines.Where(l => l.Kind == Markdown.Kind.Text && Markdown.Heading(l.Line) is (2, _)).Select(l => l.Number - 1).ToList();
        string Join(int from, int to) => string.Join('\n', lines.Skip(from).Take(to - from).Select(l => l.Line));
        if (starts.Count == 0)
        {
            return (text, []);
        }

        var entries = new List<Entry>();
        for (var i = 0; i < starts.Count; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1] : lines.Count;
            entries.Add(new Entry(Identity(Markdown.Heading(lines[starts[i]].Line)!.Value.Text), Join(starts[i], end)));
        }

        return (Join(0, starts[0]), entries);
    }

    /// <summary>A release entry's opening paragraph: what's between its heading and its first section.</summary>
    public static string Opening(string entry)
    {
        var lines = Markdown.Walk(entry).Lines.Skip(1)
            .TakeWhile(l => l.Kind != Markdown.Kind.Text || (l.Line.Trim() != $"**{Config.Upgrading}:**" && Markdown.Heading(l.Line) is not (3, _)))
            .Select(l => l.Line);
        return string.Join('\n', lines).Trim();
    }

    /// <summary>A paragraph that is the draft line and nothing else: notes that quote it are about it, not one.</summary>
    public static bool HasDraft(string text) =>
        Markdown.Walk(text).Lines.Any(l => l.Kind == Markdown.Kind.Text && l.Line.Trim() == Draft);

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
        // The largest bumps lead each section, so what breaks is read first; filename order breaks ties.
        var ranked = changes.OrderByDescending(c => c.Bump is { } bump ? (int)bump : -1).ToList();
        foreach (var name in order)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var parts = ranked.SelectMany(c => c.Sections).Where(s => s.Name == name)
                .Select(s => Unseen(s.Content, seen)).Where(p => p.Length > 0).ToList();
            if (parts.Count == 0)
            {
                continue;
            }

            var body = new StringBuilder(parts[0]);
            for (var i = 1; i < parts.Count; i++)
            {
                // Lists continue as one list; anything else is its own paragraph.
                body.Append(IsList(parts[i - 1]) && IsList(parts[i]) ? "\n" : "\n\n").Append(parts[i]);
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

    /// <summary>
    /// A list's items that no earlier change in the section already wrote, word for word: several changes often carry
    /// the same note. Anything but a list is kept whole.
    /// </summary>
    private static string Unseen(string content, HashSet<string> seen)
    {
        if (!IsList(content))
        {
            return content;
        }

        var lines = content.Split('\n');

        var items = new List<List<string>>();
        foreach (var line in lines)
        {
            if (TopLevelItem().IsMatch(line))
            {
                items.Add([line]);
            }
            else
            {
                items[^1].Add(line);
            }
        }

        return string.Join('\n', items.Select(i => string.Join('\n', i).TrimEnd()).Where(seen.Add));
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

    /// <summary>Only a list: every line an item, or indented under one.</summary>
    private static bool IsList(string content)
    {
        var lines = content.Split('\n');
        return TopLevelItem().IsMatch(lines[0]) && lines.All(l => l.Length == 0 || char.IsWhiteSpace(l[0]) || TopLevelItem().IsMatch(l));
    }

    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-(0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*)(\.(0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*))*)?\z")]
    private static partial Regex SemVer();

    [GeneratedRegex(@"^\S+ \((\d{4}-\d{2}-\d{2})\)$")]
    private static partial Regex DatedHeading();

    [GeneratedRegex(@"^([-*+]|\d+[.)])\s")]
    private static partial Regex TopLevelItem();
}
