using System.Text;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

namespace Vise.CodeIntel.Tests;

public sealed class CodeMapTests
{
    private static readonly (string Path, string Text)[] Tree =
    [
        ("src/Cart.cs", "class Cart\n{\n    public int Total() => 0;\n}\n"),
        ("src/Util.cs", "class Util { public static int Get() => 1; }\n"),
        ("src/Other.cs", "class Other { public int Get() => 2; }\n"),
        ("third_party/lib/Cart.cs", "class Cart { }\n"),
        ("src/Box.cs", "class Box { int value; }\n"),
        ("tools/report.py", "def Total(rows):\n    return 0\n"),
    ];

    // value is a keyword of C# here, not Box's field; Total is C#'s, not the Python script's.
    private const string Brief = "var cart = new Cart();\nreturn cart.Total() + Util.Get();\nset { total = value; }\n";

    private static CodeIndex Index()
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var bytes = Tree.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Text), StringComparer.Ordinal);
        var tree = new TreeIndex([.. Tree.Select(f => builder.Parse(f.Path, "h", bytes[f.Path], catalog.ForFile(f.Path)!))]);
        return new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p => bytes.GetValueOrDefault(p), builder, ["third_party/lib"]);
    }

    private static List<string> Map(params ShownRange[] shown) => Map(0, shown);

    private static List<string> Map(int commonNames, params ShownRange[] shown) =>
        [.. CodeMap.Related(Index(), [("src/Brief.cs", Brief)], shown, commonNames).Select(f => $"{f.Path} {f.Weight} {string.Join(",", f.Definitions.Select(d => d.Name))}")];

    [Fact]
    public void Rare_names_and_types_weigh_most_and_reference_trees_stay_out()
    {
        // Cart: a type holding Total, defined once outside mounted trees (2) plus Total (1); Util (1) plus half of Get; the other half of Get.
        Assert.Equal(["src/Cart.cs 3 Cart,Total", "src/Util.cs 1.5 Util,Get", "src/Other.cs 0.5 Get"], Map());
    }

    [Fact]
    public void A_definition_on_lines_already_shown_is_no_news()
    {
        Assert.Equal(["src/Util.cs 1.5 Util,Get", "src/Cart.cs 1 Total", "src/Other.cs 0.5 Get"], Map(new ShownRange("src/Cart.cs", 1, 2)));
    }

    [Fact]
    public void A_name_defined_in_more_places_than_the_limit_is_too_common_to_follow()
    {
        Assert.Equal(["src/Cart.cs 3 Cart,Total", "src/Util.cs 1 Util"], Map(1));
        Assert.Equal(Map(), Map(2));
    }

    [Fact]
    public void The_same_text_gives_the_same_map()
    {
        Assert.Equal(Map(), Map());
        Assert.Empty(CodeMap.Related(Index(), [("notes.txt", Brief)], []));
    }
}
