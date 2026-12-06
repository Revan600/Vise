using System.Text;
using System.Text.RegularExpressions;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

namespace Vise.Review.Tests;

public sealed class FactPackTests
{
    private static FactPack Pack(params (string Path, string Code)[] files)
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([.. files.Select(f => builder.Parse(f.Path, "h", Encoding.UTF8.GetBytes(f.Code), catalog.ForFile(f.Path)!))]);
        var texts = files.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Code));
        var code = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p => texts.GetValueOrDefault(p), builder);
        return new FactPack(code, [new Regex("^tests/")], new Regex("assert"));
    }

    private static FileDiff Change(string path, int line, string[] removed, string[] added) => new(path, false, false,
    [
        .. removed.Select((r, i) => new DiffLine('-', line + i, 0, r)),
        .. added.Select((a, i) => new DiffLine('+', 0, line + i, a)),
    ]);

    [Theory]
    [InlineData("    string? name = null;", "    string name = \"\";")]
    [InlineData("    var rate = bulk ? 0.1 : 0.0;", "    var rate = 0.1;")]
    [InlineData("    // if the cart is empty", "    // the cart")]
    public void A_nullable_type_a_choice_or_a_comment_is_no_condition(string removed, string added) =>
        Assert.Empty(Pack().Build([Change("src/a.cs", 3, [removed], [added])]).Items);

    [Fact]
    public void A_renamed_term_with_the_same_comparison_is_no_item_and_a_lost_term_is()
    {
        var renamed = Pack().Build([Change("src/a.cs", 3, ["    if (total > limit) {"], ["    if (sum > limit) {"])]);
        var thinned = Pack().Build([Change("src/a.cs", 3, ["    if (total > limit && !vip) {"], ["    if (total > limit) {"])]);

        Assert.Empty(renamed.Items);
        Assert.Contains("Gone from the condition: vip", Assert.Single(thinned.Items));
    }

    [Fact]
    public void Past_its_quota_a_kind_of_item_is_said_in_a_note()
    {
        var removed = Enumerable.Range(1, FactPack.MaxConditions + 2).Select(n => $"    if (flag{n}) {{").ToArray();

        var pack = Pack().Build([Change("src/a.cs", 3, removed, [])]);

        Assert.Equal(FactPack.MaxConditions, pack.Items.Count);
        Assert.Contains(pack.Notes, n => n.StartsWith("2 more removed or thinned conditions", StringComparison.Ordinal));
    }

    [Fact]
    public void A_changed_definition_names_its_uses_the_work_did_not_touch()
    {
        var pack = Pack(
            ("shop/pricing.py", "class Pricing:\n    def total(self, items):\n        return len(items)\n"),
            ("shop/cart.py", "def checkout(p, items):\n    return p.total(items)\n"));

        var built = pack.Build([Change("shop/pricing.py", 3, ["        return len(items)"], ["        return len(items) * 2"])]);

        var item = Assert.Single(built.Items);
        Assert.StartsWith("Who uses what changed. `Pricing.total` (shop/pricing.py:2-3)", item);
        Assert.Contains("[not touched] shop/cart.py:2: return p.total(items)", item);
    }
}
