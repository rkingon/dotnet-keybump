namespace KeyBump;

/// <summary>
/// Walks markdown line by line, telling which lines are fenced code or block comments, so headings and comments in a
/// code sample are never read as structure.
/// </summary>
internal static class Markdown
{
    public enum Kind
    {
        Text,
        Fenced,
        Comment,
    }

    public sealed record Walked(IReadOnlyList<(int Number, string Line, Kind Kind)> Lines, string? Unclosed);

    public static Walked Walk(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var walked = new List<(int, string, Kind)>(lines.Length);
        var opened = 0;
        string? fence = null;
        var inComment = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart(' ');
            var indent = line.Length - trimmed.Length;
            if (fence is not null)
            {
                if (indent < 4 && trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.TrimStart(fence[0]).Trim().Length == 0)
                {
                    fence = null;
                }

                walked.Add((i + 1, line, Kind.Fenced));
            }
            else if (inComment)
            {
                inComment = !line.Contains("-->", StringComparison.Ordinal);
                walked.Add((i + 1, line, Kind.Comment));
            }
            else if (indent < 4 && Opens(trimmed) is { } marker)
            {
                fence = marker;
                opened = i + 1;
                walked.Add((i + 1, line, Kind.Fenced));
            }
            else if (indent < 4 && trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                inComment = !trimmed[4..].Contains("-->", StringComparison.Ordinal);
                opened = i + 1;
                walked.Add((i + 1, line, Kind.Comment));
            }
            else
            {
                walked.Add((i + 1, line, Kind.Text));
            }
        }

        var unclosed = fence is not null ? $"the code fence opened at line {opened} is never closed"
            : inComment ? $"the comment opened at line {opened} is never closed"
            : null;
        return new Walked(walked, unclosed);
    }

    /// <summary>An ATX heading's level and text, or null.</summary>
    public static (int Level, string Text)? Heading(string line)
    {
        var trimmed = line.TrimStart(' ');
        if (line.Length - trimmed.Length >= 4)
        {
            return null;
        }

        var level = trimmed.Length - trimmed.TrimStart('#').Length;
        if (level is < 1 or > 6 || (trimmed.Length > level && trimmed[level] != ' '))
        {
            return null;
        }

        var text = trimmed[level..].Trim();
        var closing = text.TrimEnd('#');
        if (closing.Length < text.Length && (closing.Length == 0 || closing[^1] == ' '))
        {
            text = closing.TrimEnd();
        }

        return (level, text);
    }

    private static string? Opens(string trimmed)
    {
        foreach (var marker in (ReadOnlySpan<char>)['`', '~'])
        {
            var length = trimmed.Length - trimmed.TrimStart(marker).Length;
            if (length >= 3 && (marker == '~' || !trimmed[length..].Contains('`', StringComparison.Ordinal)))
            {
                return new string(marker, length);
            }
        }

        return null;
    }
}
