using System.Text;
using System.Text.RegularExpressions;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

namespace Vise.Review.Tests;

public sealed class FactPackTests
{
    private static FactPack Pack(Func<string, int, CancellationToken, Task<string?>>? origin = null, params (string Path, string Code)[] files)
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([.. files.Select(f => builder.Parse(f.Path, "h", Encoding.UTF8.GetBytes(f.Code), catalog.ForFile(f.Path)!))]);
        var texts = files.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Code));
        var code = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p => texts.GetValueOrDefault(p), builder);
        return new FactPack(code, [new Regex("^tests/")], new Regex("assert"), origin);
    }

    private static FileDiff Change(string path, int line, string[] removed, string[] added) => new(path, false, false,
    [
        .. removed.Select((r, i) => new DiffLine('-', line + i, 0, r)),
        .. added.Select((a, i) => new DiffLine('+', 0, line + i, a)),
    ]);

    private static async Task<IReadOnlyList<string>> Items(string removed, string added) =>
        (await Pack().BuildAsync([Change("src/a.cs", 3, [removed], [added])], TestContext.Current.CancellationToken)).Items;

    [Theory]
    [InlineData("    string? name = null;", "    string name = \"\";")]
    [InlineData("    var rate = bulk ? 0.1 : 0.0;", "    var rate = 0.1;")]
    [InlineData("    // if the cart is empty", "    // the cart")]
    public async Task A_nullable_type_a_choice_or_a_comment_is_no_item(string removed, string added) =>
        Assert.Empty(await Items(removed, added));

    [Theory]
    [InlineData("    if (total > limit && !vip) {", "    if (total > limit) {", "Gone from the condition: vip")]
    [InlineData("    if (!vip && total > limit) {", "    if (vip && total > limit) {", "The negation changed: not vip -> not (none)")]
    [InlineData("    if (vip && total > limit) {", "    if (vip || total > limit) {", "The logic changed: && -> ||")]
    [InlineData("    if (total>limit) {", "    if (total>=limit) {", "The comparison changed: > -> >=")]
    [InlineData("    if (a === b) {", "    if (a !== b) {", "The comparison changed: === -> !==")]
    [InlineData("    if (total > limit) {", "    if (sum > limit) {", "Gone from the condition: total")]
    public async Task A_condition_turned_another_way_is_an_item(string removed, string added, string expected) =>
        Assert.Contains(expected, Assert.Single(await Items(removed, added)));

    [Fact]
    public async Task A_term_added_back_far_away_does_not_hide_its_loss_here()
    {
        var far = new FileDiff("src/a.cs", false, false,
        [
            new DiffLine('-', 3, 0, "    if (total > limit && !vip) {"),
            new DiffLine('+', 0, 3, "    if (total > limit) {"),
            new DiffLine('+', 0, 200, "    var vip = Load();"),
        ]);

        var pack = await Pack().BuildAsync([far], TestContext.Current.CancellationToken);

        Assert.Contains("Gone from the condition: vip", Assert.Single(pack.Items));
    }

    [Fact]
    public async Task Past_its_quota_a_kind_of_item_is_said_in_a_note()
    {
        var removed = Enumerable.Range(1, FactPack.MaxConditions + 2).Select(n => $"    if (flag{n}) {{").ToArray();

        var pack = await Pack().BuildAsync([Change("src/a.cs", 3, removed, [])], TestContext.Current.CancellationToken);

        Assert.Equal(FactPack.MaxConditions, pack.Items.Count);
        Assert.Contains(pack.Notes, n => n.StartsWith("2 more removed or changed conditions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_changed_definition_names_its_uses_the_work_did_not_touch()
    {
        var pack = Pack(null,
            ("shop/pricing.py", "class Pricing:\n    def total(self, items):\n        return len(items)\n"),
            ("shop/cart.py", "def checkout(p, items):\n    return p.total(items)\n"));

        var built = await pack.BuildAsync([Change("shop/pricing.py", 3, ["        return len(items)"], ["        return len(items) * 2"])], TestContext.Current.CancellationToken);

        var item = Assert.Single(built.Items);
        Assert.StartsWith("Who uses what changed. `Pricing.total` (shop/pricing.py:2-3)", item);
        Assert.Contains("[not touched] shop/cart.py:2: return p.total(items)", item);
    }

    [Fact]
    public async Task A_changed_expectation_says_where_its_old_line_came_from()
    {
        var pack = Pack((path, line, _) => Task.FromResult<string?>($"abc1234 2026-11-30 Keep the bulk rule ({path}:{line})"));

        var built = await pack.BuildAsync([Change("tests/test_cart.py", 7, ["    assert total(10) == 9"], ["    assert total(10) == 10"])], TestContext.Current.CancellationToken);

        Assert.Contains("The old line came with: abc1234 2026-11-30 Keep the bulk rule (tests/test_cart.py:7).", Assert.Single(built.Items));
    }

    [Fact]
    public async Task Multiple_changed_definitions_read_each_source_file_once_and_skip_other_languages()
    {
        var files = new (string Path, string Code)[]
        {
            ("src/box.cpp", "struct Box {\n    int Width() {\n        return 1;\n    }\n    int Height() {\n        return 2;\n    }\n};\n"),
            ("src/layout.cpp", "int area(Box b) { return b.Width() * b.Height(); }\n"),
            ("vendor/wpt.js", "function demo(b) { return b.Width() + b.Height(); }\n"),
        };
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([.. files.Select(f => builder.Parse(f.Path, "h", Encoding.UTF8.GetBytes(f.Code), catalog.ForFile(f.Path)!))]);
        var texts = files.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Code));
        var reads = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var code = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p =>
        {
            reads.AddOrUpdate(p, 1, (_, n) => n + 1);
            return texts.GetValueOrDefault(p);
        }, builder);
        var pack = new FactPack(code, [new Regex("^tests/")], new Regex("assert"));

        var diff = new FileDiff("src/box.cpp", false, false,
        [
            new DiffLine(' ', 2, 2, "    int Width() {"),
            new DiffLine('-', 3, 0, "        return 1;"),
            new DiffLine('+', 0, 3, "        return 10;"),
            new DiffLine(' ', 5, 5, "    int Height() {"),
            new DiffLine('-', 6, 0, "        return 2;"),
            new DiffLine('+', 0, 6, "        return 20;"),
        ]);

        var built = await pack.BuildAsync([diff], TestContext.Current.CancellationToken);

        Assert.Equal(2, built.Items.Count);
        Assert.All(built.Items, item => Assert.Contains("src/layout.cpp:1", item));
        Assert.All(built.Items, item => Assert.DoesNotContain("vendor/wpt.js", item));
        Assert.False(reads.ContainsKey("vendor/wpt.js"));
        Assert.Equal(1, reads["src/layout.cpp"]);
    }
}
