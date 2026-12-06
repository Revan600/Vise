using Vise.CodeIntel.Text;
using Vise.TestSupport;

namespace Vise.Prompts.Tests;

public sealed class MarkdownIncludesTests : IDisposable
{
    private readonly TempWorkspace folder = new();
    private readonly TempWorkspace outside = new();

    public void Dispose()
    {
        folder.Dispose();
        outside.Dispose();
    }

    private MarkdownIncludes Includes(int maxDepth = MarkdownIncludes.DefaultMaxDepth, int maxChars = MarkdownIncludes.DefaultMaxChars) =>
        new([folder.Root], maxDepth, maxChars);

    private string Expand(string text) => Includes().Expand(text, folder.Root).Text;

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

    [Fact]
    public void An_include_through_a_link_is_refused()
    {
        outside.With("secret.md", "secret");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(folder.Root, "linked"), outside.Root);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip($"this machine does not let the test make a link: {e.Message}");
        }

        Assert.Contains("is a link", Assert.Throws<MarkdownIncludeException>(() => Expand("@linked/secret.md")).Message);
    }

    [Fact]
    public void A_heading_with_spaces_inline_code_and_a_byte_order_mark_do_not_stop_an_include()
    {
        folder.With("rules.md", "# Top\nx\n## Two Words\none\n## Other\nthree").With("b.md", "B");
        File.WriteAllBytes(Path.Combine(folder.Root, "bom.md"), [0xEF, 0xBB, 0xBF, .. "# Start\nfirst"u8]);

        Assert.Equal("## Two Words\none", Expand("@rules.md#Two Words"));
        Assert.Equal("Use ```x``` here\nB", Expand("Use ```x``` here\n@b.md"));
        Assert.Equal("# Start\nfirst", Expand("@bom.md#Start"));
    }

    [Theory]
    [InlineData("mail me @ home")]
    [InlineData("```\n@missing.md\n```")]
    [InlineData("text @missing.md")]
    public void Lines_that_are_not_a_lone_reference_stay_as_they_are(string text) => Assert.Equal(text, Expand(text));

    [Fact]
    public void A_backslash_keeps_a_line_that_starts_with_at_as_text()
    {
        Assert.Equal("@mention stays\n  @indented too", Expand("\\@mention stays\n  \\@indented too"));
    }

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

    [Fact]
    public void Includes_may_not_read_outside_the_roots()
    {
        outside.With("secret.md", "s");
        var relative = Path.GetRelativePath(folder.Root, Path.Combine(outside.Root, "secret.md")).Replace('\\', '/');

        Assert.Contains("outside the folders", Assert.Throws<MarkdownIncludeException>(() => Expand("@" + relative)).Message);
    }

    [Fact]
    public void Nesting_and_size_have_limits()
    {
        folder.With("1.md", "@2.md").With("2.md", "@3.md").With("3.md", "deep").With("big.md", new string('x', 500));

        Assert.Equal("deep", Includes(maxDepth: 3).Expand("@1.md", folder.Root).Text);
        Assert.Contains("deeper than 2", Assert.Throws<MarkdownIncludeException>(() => Includes(maxDepth: 2).Expand("@1.md", folder.Root)).Message);
        Assert.Contains("passes 100 characters", Assert.Throws<MarkdownIncludeException>(() => Includes(maxChars: 100).Expand("@big.md", folder.Root)).Message);
    }

    [Fact]
    public void Every_file_read_is_listed_once_with_its_hash()
    {
        folder.With("brief.md", "@a.md\n@a.md#T\n@b.md").With("a.md", "# T\na").With("b.md", "b");

        var expanded = Includes().ExpandFile(Path.Combine(folder.Root, "brief.md"));

        Assert.Equal(["brief.md", "a.md", "b.md"], expanded.Files.Select(f => Path.GetFileName(f.Path)));
        Assert.All(expanded.Files, f => Assert.Equal(16, f.Hash.Length));
        Assert.Equal(5, expanded.Files[1].Bytes);
    }

    [Fact]
    public void The_outline_skips_fenced_code()
    {
        Assert.Equal(
            ["1 1 Top", "2 5 Sub"],
            MarkdownSections.Outline("# Top\n```\n# not a heading\n```\n## Sub\ntext").Select(h => $"{h.Level} {h.Line} {h.Title}"));
    }

    [Fact]
    public void Inline_code_between_triple_backticks_opens_no_fence()
    {
        Assert.Equal(
            ["1 1 Top", "2 3 Sub"],
            MarkdownSections.Outline("# Top\n```make test```\n## Sub\ntext").Select(h => $"{h.Level} {h.Line} {h.Title}"));
    }

    [Fact]
    public void A_file_reached_by_two_spellings_is_one_file_only_where_the_file_system_says_so()
    {
        folder.With("brief.md", "@a.md\n@A.md").With("a.md", "a").With("A.md", "b");

        var expanded = Includes().ExpandFile(Path.Combine(folder.Root, "brief.md"));

        // Windows and macOS see one file under both names; Linux sees two.
        Assert.Equal(OperatingSystem.IsLinux() ? 3 : 2, expanded.Files.Count);
    }
}
