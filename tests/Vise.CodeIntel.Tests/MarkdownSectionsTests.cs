using Vise.CodeIntel.Text;

namespace Vise.CodeIntel.Tests;

public sealed class MarkdownSectionsTests
{
    private static List<string> Outline(string text) =>
        [.. MarkdownSections.Outline(text).Select(h => $"{h.Level} {h.Title} {h.Line}-{h.EndLine} {h.Chars}")];

    [Fact]
    public void A_section_runs_to_the_next_heading_of_its_level_or_higher_and_knows_its_length()
    {
        var text = "# Top\nintro\n## One\nab\n### Deep\nc\n## Two\nxyz\n";

        Assert.Equal(["1 Top 1-8 43", "2 One 3-6 20", "3 Deep 5-6 10", "2 Two 7-8 10"], Outline(text));
        Assert.Equal("## One\nab\n### Deep\nc", MarkdownSections.Section(text, "One"));
        Assert.Equal(Outline(text), Outline(text.Replace("\n", "\r\n", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("# A\n~~~\n# no\n~~~\n## B\n", "1 A 1-5 21|2 B 5-5 4")]
    [InlineData("# A\n```\n~~~\n# no\n```\n## B\n", "1 A 1-6 25|2 B 6-6 4")]
    [InlineData("# A\n````\n```\n# no\n````\n## B\n", "1 A 1-6 27|2 B 6-6 4")]
    [InlineData("# A\n```\n``` not a close\n# no\n```\n## B\n", "1 A 1-6 37|2 B 6-6 4")]
    [InlineData("# A\n~~~ `ok`\n# no\n~~~\n## B\n", "1 A 1-5 26|2 B 5-5 4")]
    public void Fenced_code_closes_only_with_its_own_mark_at_least_as_long(string text, string expected)
    {
        Assert.Equal(expected.Split('|'), Outline(text));
    }
}
