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

    private const string Old = "def Legacy():\n    return 0\n";

    /// <param name="work">Files the work changes, as the index sees them now: content, or null for a deleted file.</param>
    private static DoNotTouchGate Gate(string diff, string brief = Brief, Dictionary<string, byte[]?>? work = null)
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([
            builder.Parse("src/pricing.py", "h", Encoding.UTF8.GetBytes(Code), catalog.ForFile("a.py")!),
            builder.Parse("src/old.py", "h", Encoding.UTF8.GetBytes(Old), catalog.ForFile("a.py")!)]);
        var changes = work ?? [];
        var code = new CodeIndex(() => tree, () => changes, p => changes.TryGetValue(p, out var c) ? c : null, builder);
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
        var deleted = await Gate(gone, Only("`Legacy`"), new() { ["src/old.py"] = null }).CheckAsync("STATUS: done", Token);

        Assert.Contains("`TaskChoice`: you change Pricing.TaskChoice", removed.Feedback);
        Assert.Contains("`Legacy`: you remove or rename its definition at src/old.py:1", deleted.Feedback);
    }

    [Fact]
    public async Task A_renamed_member_with_a_dotted_name_is_caught_not_taken_for_a_file()
    {
        var renamed = Code.Replace("def total(self)", "def sum(self)", StringComparison.Ordinal);

        var verdict = await Gate(Diff("src/pricing.py", 2, "    def sum(self):"), Only("`Pricing.total`"), new() { ["src/pricing.py"] = Encoding.UTF8.GetBytes(renamed) })
            .CheckAsync("STATUS: done", Token);

        Assert.Contains("`Pricing.total`: you remove or rename its definition at src/pricing.py:2", verdict.Feedback);
    }

    [Theory]
    [InlineData("Makefile", "`Makefile`")]
    [InlineData("README.MD", "`README.MD`")]
    public async Task A_file_without_an_extension_or_in_capitals_is_a_path(string path, string item)
    {
        var verdict = await Gate(Diff(path, 1, "x"), Only(item)).CheckAsync("STATUS: done", Token);

        Assert.Contains($"{item}: you change {path}", verdict.Feedback);
    }

    [Theory]
    [InlineData("TOUCHED: TaskChoices - a different thing\nSTATUS: done")]
    [InlineData("TOUCHED: none\nNOTES: TaskChoice was hard to follow\nSTATUS: done")]
    [InlineData("UNTOUCHED: TaskChoice\nSTATUS: done")]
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

    [Fact]
    public async Task Removing_one_of_two_namesakes_is_caught()
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        const string auth = "class Auth:\n    def check(self):\n        return 1\n";
        const string order = "class Order:\n    def check(self):\n        return 2\n";
        var tree = new TreeIndex([
            builder.Parse("src/auth.py", "h", Encoding.UTF8.GetBytes(auth), catalog.ForFile("a.py")!),
            builder.Parse("src/order.py", "h", Encoding.UTF8.GetBytes(order), catalog.ForFile("a.py")!)]);
        var changes = new Dictionary<string, byte[]?> { ["src/auth.py"] = null };
        var code = new CodeIndex(() => tree, () => changes, p => changes.TryGetValue(p, out var c) ? c : null, builder);
        const string diff = "diff --git a/src/auth.py b/src/auth.py\ndeleted file mode 100644\n--- a/src/auth.py\n+++ /dev/null\n@@ -1,3 +0,0 @@\n-class Auth:\n-    def check(self):\n-        return 1\n";

        var verdict = await new DoNotTouchGate(Only("`check`"), new FakeWorkChanges { DiffText = diff }, code).CheckAsync("STATUS: done", Token);

        Assert.Contains("`check`: you remove or rename its definition at src/auth.py:2", verdict.Feedback);
    }
}
