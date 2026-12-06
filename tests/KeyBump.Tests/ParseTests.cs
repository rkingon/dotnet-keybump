namespace KeyBump.Tests;

public sealed class ParseTests
{
    private static (ChangeFile Change, List<string> Errors) Parse(string text)
    {
        var errors = new List<string>();
        return (ChangeFile.Parse(".keybump/x.md", text, errors), errors);
    }

    [Fact]
    public void Sections_keep_their_markdown_as_written()
    {
        var (change, errors) = Parse("""
            <!-- a template comment -->

            ## Upgrading
            - one
              continued

            ## Docs
            Prose, with `<!-- runs: quickstart -->` inline.

            A second paragraph.
            """);

        Assert.Empty(errors);
        Assert.Equal(["Upgrading", "Docs"], change.Sections.Select(s => s.Name));
        Assert.Equal("- one\n  continued", change.Sections[0].Content);
        Assert.Equal("Prose, with `<!-- runs: quickstart -->` inline.\n\nA second paragraph.", change.Sections[1].Content);
    }

    [Fact]
    public void Fenced_headings_and_comments_are_content()
    {
        var (change, errors) = Parse("""
            ## Docs
            ```md
            ## Not a section
            <!-- not a comment -->
            ```
            """);

        Assert.Empty(errors);
        Assert.Contains("## Not a section", change.Sections.Single().Content, StringComparison.Ordinal);
        Assert.Contains("<!-- not a comment -->", change.Sections.Single().Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Block_comments_inside_a_section_are_dropped()
    {
        var (change, errors) = Parse("## Docs\n<!--\nhint\n-->\n- real\n");
        Assert.Empty(errors);
        Assert.Equal("- real", change.Sections.Single().Content);
    }

    [Theory]
    [InlineData("<!-- only the template -->\n", "no sections")]
    [InlineData("## Docs\n\n<!-- nothing -->\n## Upgrading\n- x\n", "\"Docs\" is empty")]
    [InlineData("## Docs\n- a\n## Docs\n- b\n", "appears twice")]
    [InlineData("# Title\n## Docs\n- a\n", "no title")]
    [InlineData("Intro\n## Docs\n- a\n", "before the first ## heading")]
    [InlineData("## Docs\n### Example\n- a\n", "heading inside \"Docs\"")]
    [InlineData("## Docs\n```\n- a\n", "never closed")]
    [InlineData("## Docs\n- a\n<!--\n## Upgrading\n", "never closed")]
    public void Malformed_changes_are_refused(string text, string message)
    {
        var (_, errors) = Parse(text);
        Assert.Contains(errors, e => e.Contains(message, StringComparison.Ordinal));
    }
}
