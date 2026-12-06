namespace KeyBump;

internal sealed record Section(string Name, string Content, int Line);

/// <summary>A change: <c>.keybump/&lt;slug&gt;.md</c>, its bump and its <c>##</c> sections in the order written.</summary>
internal sealed record ChangeFile(string RelativePath, Bump? Bump, IReadOnlyList<Section> Sections)
{
    public const string Directory = ".keybump";

    public static IReadOnlyList<string> Find(string root)
    {
        var directory = Path.Combine(root, Directory);
        return System.IO.Directory.Exists(directory)
            ? [.. System.IO.Directory.EnumerateFiles(directory, "*.md")
                .Where(path => IsChange(Path.GetFileName(path)))
                .Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>A file that is a change: markdown directly in .keybump/, not one of its reserved names.</summary>
    public static bool IsChange(string fileName) => fileName.EndsWith(".md", StringComparison.Ordinal) && !IsReserved(fileName[..^3]);

    public static bool IsReserved(string slug) => slug.Equals("README", StringComparison.OrdinalIgnoreCase) || slug.Equals("config", StringComparison.OrdinalIgnoreCase);

    public static ChangeFile Parse(string relativePath, string text, List<string> errors)
    {
        var (bump, body) = Frontmatter(relativePath, text, errors);
        var sections = new List<Section>();
        string? name = null;
        var nameLine = 0;
        var content = new List<string>();

        void Close()
        {
            if (name is null)
            {
                return;
            }

            var body = string.Join('\n', content).Trim('\n').TrimEnd();
            if (body.Trim().Length == 0)
            {
                errors.Add($"{relativePath}:{nameLine}: \"{name}\" is empty: write what changed under it, or remove the heading.");
            }
            else if (sections.Any(s => s.Name == name))
            {
                errors.Add($"{relativePath}:{nameLine}: \"{name}\" appears twice: one section per heading.");
            }
            else
            {
                sections.Add(new Section(name, body, nameLine));
            }

            content.Clear();
        }

        var walked = Markdown.Walk(body);
        if (walked.Unclosed is { } unclosed)
        {
            errors.Add($"{relativePath}: {unclosed}.");
            return new ChangeFile(relativePath, bump, []);
        }

        foreach (var (number, line, kind) in walked.Lines)
        {
            if (kind == Markdown.Kind.Comment)
            {
                continue;
            }

            var heading = kind == Markdown.Kind.Text ? Markdown.Heading(line) : null;
            if (heading is (2, var headingText))
            {
                Close();
                name = headingText;
                nameLine = number;
            }
            else if (heading is (1, _))
            {
                errors.Add($"{relativePath}:{number}: a change has no title (#): its sections are ## headings.");
            }
            else if (heading is not null && name is not null)
            {
                // Rendered, a section is a ### heading: one inside it would read as a sibling package.
                errors.Add($"{relativePath}:{number}: a heading inside \"{name}\": write it as a bold lead-in (**...:**) instead.");
            }
            else if (name is not null)
            {
                content.Add(line);
            }
            else if (line.Trim().Length > 0)
            {
                errors.Add($"{relativePath}:{number}: text before the first ## heading: everything in a change belongs to a section.");
                break;
            }
        }

        Close();
        if (sections.Count == 0 && !errors.Any(e => e.StartsWith(relativePath + ":", StringComparison.Ordinal)))
        {
            errors.Add($"{relativePath}: no sections: write at least one `## <Section>` with what changed under it.");
        }

        return new ChangeFile(relativePath, bump, sections);
    }

    /// <summary>
    /// The <c>---</c> block a change may open with, and the text after it with the block's lines blanked, so every line
    /// keeps its number.
    /// </summary>
    private static (Bump? Bump, string Body) Frontmatter(string relativePath, string text, List<string> errors)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines[0].TrimEnd() != "---")
        {
            return (null, text);
        }

        var close = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
        if (close < 0)
        {
            errors.Add($"{relativePath}:1: the --- block is never closed.");
            return (null, "");
        }

        Bump? bump = null;
        for (var i = 1; i < close; i++)
        {
            if (lines[i].Trim().Length == 0)
            {
                continue;
            }

            var colon = lines[i].IndexOf(':', StringComparison.Ordinal);
            var key = colon < 0 ? lines[i].Trim() : lines[i][..colon].Trim();
            var value = colon < 0 ? "" : lines[i][(colon + 1)..].Trim();
            if (key != "bump")
            {
                errors.Add($"{relativePath}:{i + 1}: \"{key}\" isn't a change's setting: the --- block holds only bump.");
            }
            else if (Versioning.TryParseBump(value, out var parsed))
            {
                bump = parsed;
            }
            else
            {
                errors.Add($"{relativePath}:{i + 1}: bump \"{value}\" isn't one: major, minor or patch.");
            }
        }

        for (var i = 0; i <= close; i++)
        {
            lines[i] = "";
        }

        return (bump, string.Join('\n', lines));
    }
}
