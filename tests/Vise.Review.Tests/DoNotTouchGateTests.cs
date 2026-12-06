using System.Text;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.TestSupport;

namespace Vise.Review.Tests;

public sealed class DoNotTouchGateTests
{
    private const string Brief = """
        # Fix the discount

        ## Do not touch

        - `TaskChoice` and the market code under `src/market/`: others work there.
        - `**/*.yaml`

        ## Tests

        - `DiscountTests`
        """;

    private const string Code = "class Pricing:\n    def total(self):\n        return 1\n\n    def TaskChoice(self):\n        return 2\n";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DoNotTouchGate Gate(string diff, string brief = Brief)
    {
        var builder = new IndexBuilder(LanguageCatalog.BuiltIn(), SourceText.Utf8Only);
        var tree = new TreeIndex([builder.Parse("src/pricing.py", "h", Encoding.UTF8.GetBytes(Code), LanguageCatalog.BuiltIn().ForFile("a.py")!)]);
        var code = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), _ => null, builder);
        return new DoNotTouchGate(brief, new FakeWorkChanges { DiffText = diff }, code);
    }

    private static string Only(string brief) => $"# Task\n\n## Do not touch\n\n- {brief}\n";

    [Fact]
    public async Task A_dotted_member_is_a_name_and_a_dotted_file_a_path()
    {
        var member = await Gate(Diff("src/pricing.py", 3, "        return 2"), Only("`Pricing.total`")).CheckAsync("STATUS: done", Token);
        var file = await Gate(Diff("README.md", 1, "x"), Only("`README.md`")).CheckAsync("STATUS: done", Token);

        Assert.Contains("`Pricing.total`: you change Pricing.total at src/pricing.py:2", member.Feedback);
        Assert.Contains("`README.md`: you change README.md", file.Feedback);
    }

    [Fact]
    public async Task Removed_lines_alone_and_a_definition_taken_away_are_changes_too()
    {
        const string removedOnly = "diff --git a/src/pricing.py b/src/pricing.py\n--- a/src/pricing.py\n+++ b/src/pricing.py\n@@ -6,2 +6,1 @@\n         return 2\n-        log()\n";
        const string gone = "diff --git a/src/old.py b/src/old.py\ndeleted file mode 100644\n--- a/src/old.py\n+++ /dev/null\n@@ -1,2 +0,0 @@\n-def Legacy():\n-    return 0\n";

        var removed = await Gate(removedOnly).CheckAsync("STATUS: done", Token);
        var deleted = await Gate(gone, Only("`Legacy`")).CheckAsync("STATUS: done", Token);

        Assert.Contains("`TaskChoice`: you change Pricing.TaskChoice", removed.Feedback);
        Assert.Contains("`Legacy`: you remove its definition at src/old.py", deleted.Feedback);
    }

    [Theory]
    [InlineData("TOUCHED: TaskChoices - a different thing\nSTATUS: done")]
    [InlineData("TOUCHED: none\nNOTES: TaskChoice was hard to follow\nSTATUS: done")]
    public async Task Only_the_touched_section_naming_the_item_itself_explains_it(string report)
    {
        var verdict = await Gate(Diff("src/pricing.py", 6, "        return 3")).CheckAsync(report, Token);

        Assert.False(verdict.Passed);
    }

    private static string Diff(string path, int line, string text) => $"diff --git a/{path} b/{path}\n--- a/{path}\n+++ b/{path}\n@@ -{line},1 +{line},1 @@\n-old\n+{text}\n";

    [Fact]
    public void The_items_come_from_the_section_only() =>
        Assert.Equal(["TaskChoice", "src/market/", "**/*.yaml"], Gate("").Items);

    [Theory]
    [InlineData("src/market/fees.cs", 3, "x", "src/market/`: you change src/market/fees.cs")]
    [InlineData("content/a/b.yaml", 1, "x", "**/*.yaml`: you change content/a/b.yaml")]
    [InlineData("src/pricing.py", 6, "        return 3", "TaskChoice`: you change Pricing.TaskChoice at src/pricing.py:5")]
    public async Task A_change_to_a_named_path_or_definition_is_sent_back(string path, int line, string text, string expected)
    {
        var verdict = await Gate(Diff(path, line, text)).CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.Contains(expected, verdict.Feedback);
    }

    [Theory]
    [InlineData("src/pricing.py", 3, "        return 9", "STATUS: done")]
    [InlineData("src/market/fees.cs", 3, "x", "TOUCHED: src/market/ - the fee feeds the discount\nSTATUS: done")]
    public async Task Other_changes_and_explained_ones_pass(string path, int line, string text, string report)
    {
        Assert.True((await Gate(Diff(path, line, text)).CheckAsync(report, Token)).Passed);
    }
}
