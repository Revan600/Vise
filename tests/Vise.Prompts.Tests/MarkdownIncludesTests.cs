using Vise.TestSupport;

namespace Vise.Prompts.Tests;

public sealed class MarkdownIncludesTests : IDisposable
{
    private readonly TempWorkspace folder = new();

    public void Dispose() => folder.Dispose();

    private string Expand(string text) => MarkdownIncludes.Expand(text, folder.Root);

    [Fact]
    public void A_whole_file_is_included_and_its_own_includes_are_relative_to_it()
    {
        folder.With("docs/a.md", "A\n@b.md").With("docs/b.md", "B");

        Assert.Equal("before\nA\nB\nafter", Expand("before\n@docs/a.md\nafter"));
    }

    [Fact]
    public void A_section_runs_to_the_next_heading_of_its_level_or_higher()
    {
        folder.With("rules.md", "# Top\nx\n## Rules\none\n### Detail\ntwo\n## Other\nthree");

        Assert.Equal("## Rules\none\n### Detail\ntwo", Expand("@rules.md#Rules"));
    }

    [Theory]
    [InlineData("mail me @ home")]
    [InlineData("```\n@missing.md\n```")]
    [InlineData("text @missing.md")]
    public void Lines_that_are_not_a_lone_reference_stay_as_they_are(string text) => Assert.Equal(text, Expand(text));

    [Theory]
    [InlineData("@missing.md", "no file")]
    [InlineData("@self.md", "includes itself")]
    [InlineData("@self.md#Nowhere", "no heading")]
    [InlineData("@https://example.com/x.md", "not URLs")]
    public void A_broken_reference_is_an_error_that_says_why(string text, string reason)
    {
        folder.With("self.md", "@self.md");

        Assert.Contains(reason, Assert.Throws<MarkdownIncludeException>(() => Expand(text)).Message);
    }
}
