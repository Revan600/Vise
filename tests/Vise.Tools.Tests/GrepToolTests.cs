using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.TestSupport;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Tools.Tests;

public sealed class GrepToolTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DirectoryFiles Files => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    private Task<ToolOutcome> Grep(JsonObject input, GrepOptions? options = null, bool cards = false) =>
        new GrepTool(Files, null, cards ? Index() : null, options).InvokeAsync(input, Token);

    // The workspace's code as the run's index would see it.
    private CodeIndex Index()
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var files = Files;
        var parsed = files.Files("").Where(p => catalog.ForFile(p) is not null).Select(p => builder.Parse(p, "h", files.Read(p), catalog.ForFile(p)!));
        var tree = new TreeIndex([.. parsed]);
        return new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p => files.FileExists(p) ? files.Read(p) : null, builder);
    }

    private static string Numbered(int count, Func<int, string> line) => string.Join('\n', Enumerable.Range(1, count).Select(line)) + "\n";

    [Fact]
    public async Task Context_marks_the_lines_around_and_separates_the_groups()
    {
        workspace.With("a.txt", Numbered(9, n => n is 2 or 8 ? $"hit {n}" : $"line {n}"));

        var outcome = await Grep(new JsonObject { ["pattern"] = "hit", ["context"] = 1 });

        Assert.Equal("a.txt-1- line 1\na.txt:2: hit 2\na.txt-3- line 3\n--\na.txt-7- line 7\na.txt:8: hit 8\na.txt-9- line 9\n", outcome.Content);
    }

    [Fact]
    public async Task Each_file_shows_its_first_matches_and_the_note_counts_the_rest()
    {
        workspace.With("many.txt", Numbered(30, n => $"hit {n}")).With("few.txt", "hit\n");

        var outcome = await Grep(new JsonObject { ["pattern"] = "hit" }, new GrepOptions { MaxPerFile = 5 });

        Assert.Contains("few.txt:1: hit\n", outcome.Content);
        Assert.Contains("many.txt:5: hit 5\n", outcome.Content);
        Assert.DoesNotContain("many.txt:6:", outcome.Content);
        Assert.Contains("[only the first 5 matches per file are shown; all of them: many.txt: 30 matches]", outcome.Content);
    }

    [Fact]
    public async Task A_search_over_the_budget_answers_with_matches_per_file_and_the_first_ones()
    {
        for (var i = 0; i < 6; i++)
        {
            workspace.With($"f{i}.txt", Numbered(10 + i, n => $"hit {new string('x', 80)} {n}"));
        }

        var outcome = await Grep(new JsonObject { ["pattern"] = "hit" }, new GrepOptions { BudgetChars = 3_000 });

        Assert.StartsWith("Too many results (75 matches in 6 files)", outcome.Content);
        Assert.Contains("    15  f5.txt\n", outcome.Content);
        Assert.Contains("First matches:\nf0.txt:1: hit", outcome.Content);
        Assert.EndsWith("[...]\n", outcome.Content);
    }

    [Fact]
    public async Task Context_that_does_not_fit_is_left_out_when_the_lines_alone_fit()
    {
        workspace.With("a.txt", Numbered(200, n => n % 20 == 0 ? $"hit {n}" : $"filler line {new string('y', 60)}"));

        var outcome = await Grep(new JsonObject { ["pattern"] = "hit", ["context"] = 10 }, new GrepOptions { BudgetChars = 2_000 });

        Assert.StartsWith("[context left out", outcome.Content);
        Assert.Contains("a.txt:20: hit 20\n", outcome.Content);
        Assert.DoesNotContain("filler", outcome.Content);
    }

    [Fact]
    public async Task A_yaml_match_names_the_block_it_stands_in()
    {
        workspace.With("tree.yaml", "branches:\n  - label: flee\n    when: hp_low\n  - label: fight\n    when: enemy_near\ntests:\n  - name: runs away\n    when: hp_low\n");
        var rule = new AnnotationRule { Keys = ["label", "name"], Label = "branch", Sections = new() { ["tests"] = "test" } };

        var configured = await Grep(new JsonObject { ["pattern"] = "hp_low" }, new GrepOptions { Annotate = [rule] });
        var plain = await Grep(new JsonObject { ["pattern"] = "hp_low" });
        var none = await Grep(new JsonObject { ["pattern"] = "hp_low" }, new GrepOptions { Annotate = [] });

        Assert.Equal("tree.yaml:3:     when: hp_low   <- branch flee\ntree.yaml:8:     when: hp_low   <- test runs away\n", configured.Content);
        Assert.Contains("tree.yaml:3:     when: hp_low   <- flee\n", plain.Content);
        Assert.Equal("tree.yaml:3:     when: hp_low\ntree.yaml:8:     when: hp_low\n", none.Content);
    }

    [Fact]
    public async Task A_yaml_match_outside_any_named_block_names_its_top_level_key()
    {
        workspace.With("cfg.yaml", "limits:\n  bulk: 10\nname: shop\n");

        var outcome = await Grep(new JsonObject { ["pattern"] = "bulk" });

        Assert.Equal("cfg.yaml:2:   bulk: 10   <- limits\n", outcome.Content);
    }

    [Fact]
    public async Task A_glob_without_a_slash_matches_the_file_name_in_any_folder()
    {
        workspace.With("src/deep/a.cs", "Total\n").With("src/b.py", "Total\n").With("c.md", "Total\n");

        var outcome = await Grep(new JsonObject { ["pattern"] = "Total", ["glob"] = "*.{cs,py}" });

        Assert.Equal("src/b.py:1: Total\nsrc/deep/a.cs:1: Total\n", outcome.Content);
    }

    [Fact]
    public async Task No_matches_says_where_the_pattern_is_one_step_away()
    {
        workspace.With("src/a.txt", "Bulk rate\n").With("docs/b.txt", "other\n");

        var anyCase = await Grep(new JsonObject { ["pattern"] = "BULK" });
        var elsewhere = await Grep(new JsonObject { ["pattern"] = "Bulk", ["path"] = "docs" });

        Assert.Equal("no matches\n[with ignore_case there are: 1 match - src/a.txt (1)]", anyCase.Content);
        Assert.Equal("no matches\n[outside the path and glob you gave, the workspace has: 1 match - src/a.txt (1)]", elsewhere.Content);
    }

    [Fact]
    public async Task More_patterns_are_answered_in_one_call_under_their_own_heads()
    {
        workspace.With("a.txt", "alpha\nbeta\n");

        var outcome = await Grep(new JsonObject { ["pattern"] = "alpha", ["more_patterns"] = new JsonArray("beta", "gamma") });

        Assert.Equal("=== alpha\na.txt:1: alpha\n\n=== beta\na.txt:2: beta\n\n=== gamma\nno matches\n\n", outcome.Content);
    }

    [Fact]
    public async Task Fixed_string_takes_the_pattern_literally_and_a_missing_path_is_an_error()
    {
        workspace.With("a.txt", "a.b(c)\naxb\n");

        var literal = await Grep(new JsonObject { ["pattern"] = "a.b(c)", ["fixed_string"] = true });
        var missing = await Grep(new JsonObject { ["pattern"] = "a", ["path"] = "nowhere" });

        Assert.Equal("a.txt:1: a.b(c)\n", literal.Content);
        Assert.True(missing.IsError);
    }

    [Fact]
    public async Task A_bare_name_returns_its_symbol_card_and_raw_returns_lines()
    {
        workspace.With("src/Prices.cs", "class Prices\n{\n    int Total(int n) => n * 2;\n}\n");
        workspace.With("src/Cart.cs", "class Cart\n{\n    void Pay(Prices p)\n    {\n        var t = p.Total(3);\n    }\n}\n");
        workspace.With("docs/prices.md", "Total is twice the count.\n");

        var card = await Grep(new JsonObject { ["pattern"] = "Total" }, cards: true);
        var raw = await Grep(new JsonObject { ["pattern"] = "Total", ["raw"] = true }, cards: true);

        Assert.StartsWith("Total: symbol card.", card.Content);
        Assert.Contains("Defined (1):\n  src/Prices.cs:3  method Prices.Total  int Total(int n)\n"
            + "Read one whole with its doc comment: read {\"path\": \"src/Prices.cs\", \"symbol\": \"Prices.Total\"}\n", card.Content);
        Assert.Contains("Used in 1 place:\n  src/Cart.cs:5  in Cart.Pay: var t = p.Total(3);\n", card.Content);
        Assert.Contains("Mentioned outside code: 1 line:\n  docs/prices.md:1: Total is twice the count.\n", card.Content);
        Assert.DoesNotContain("symbol card", raw.Content);
        Assert.Contains("src/Cart.cs:5:         var t = p.Total(3);\n", raw.Content);
    }

    [Theory]
    [InlineData("public double Quote", "Quote: symbol card.")]
    [InlineData("long Quote", "Quote: symbol card.")]
    [InlineData("class Shelf|public class Shelf", "Shelf: symbol card.")]
    [InlineData("public long Quote|class Shelf", "public long Quote|class Shelf: one short symbol card per name.")]
    [InlineData("new Shelf", "src/Till.cs:5:         var shelf = new Shelf();")]
    [InlineData("return Quote", "src/Till.cs:6:         return Quote(shelf);")]
    [InlineData("record struct Shelf", "no matches")]
    public async Task A_pattern_written_as_a_declaration_gets_the_card_of_its_name_and_code_gets_its_lines(string pattern, string start)
    {
        workspace.With("src/Shelf.cs", "class Shelf\n{\n    public long Quote(double hours) => 0;\n}\n");
        workspace.With("src/Till.cs", "class Till\n{\n    int Ring()\n    {\n        var shelf = new Shelf();\n        return Quote(shelf);\n    }\n}\n");

        var found = await Grep(new JsonObject { ["pattern"] = pattern }, cards: true);
        var raw = await Grep(new JsonObject { ["pattern"] = pattern, ["raw"] = true }, cards: true);

        Assert.StartsWith(start, found.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("symbol card", raw.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_search_that_finds_nothing_says_where_the_names_it_holds_are_defined(bool indexed)
    {
        workspace.With("src/Economy/ExchangeSnapshot.cs", "class ExchangeSnapshot\n{\n    public long Quote(double hours) => 0;\n    public double Exp(long points) => 0;\n}\n");
        workspace.With("src/Bricks/Exchange.cs", "class Exchange\n{\n}\n");

        // The declaration written with another return type, in the wrong file, with an escape that names nothing (\w).
        var nothing = await Grep(new JsonObject { ["pattern"] = @"public double Quote|Exp\(|HasHour|\w+Rate", ["glob"] = "Exchange.cs", ["context"] = 4 },
            cards: indexed);

        Assert.StartsWith("no matches", nothing.Content, StringComparison.Ordinal);
        Assert.Equal(indexed, nothing.Content.Contains(
            "[the code defines names of the pattern, maybe not as the pattern writes them:\n"
            + "  Quote: src/Economy/ExchangeSnapshot.cs:3  method ExchangeSnapshot.Quote  public long Quote(double hours)\n"
            + "  Exp: src/Economy/ExchangeSnapshot.cs:4  method ExchangeSnapshot.Exp  public double Exp(long points)]", StringComparison.Ordinal));
        Assert.DoesNotContain("HasHour:", nothing.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("public:", nothing.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_or_glob_narrows_a_card_s_uses_and_its_definitions_are_found_anywhere()
    {
        workspace.With("src/Cart.cs", "class Cart\n{\n    public int Total() => 1;\n}\n");
        workspace.With("src/Till.cs", "class Till\n{\n    int Ring(Cart cart) => cart.Total();\n}\n");
        workspace.With("tests/CartTests.cs", "class CartTests\n{\n    int Sums(Cart cart) => cart.Total();\n}\n");
        workspace.With("docs/cart.md", "Total sums the cart.\n");

        var everywhere = await Grep(new JsonObject { ["pattern"] = "Total" }, cards: true);
        var underTests = await Grep(new JsonObject { ["pattern"] = "Total", ["path"] = "tests" }, cards: true);
        var byGlob = await Grep(new JsonObject { ["pattern"] = "Total", ["glob"] = "*Tests.cs" }, cards: true);
        var several = await Grep(new JsonObject { ["pattern"] = "Total|Cart", ["path"] = "tests", ["glob"] = "*.cs" }, cards: true);

        Assert.Contains("Used in 2 places:\n", everywhere.Content, StringComparison.Ordinal);
        Assert.Contains("Mentioned outside code: 1 line", everywhere.Content, StringComparison.Ordinal);
        Assert.Contains("Defined (1):\n  src/Cart.cs:3  method Cart.Total  public int Total()\n", underTests.Content, StringComparison.Ordinal);
        Assert.Contains("Used in 1 place (under tests):\n  tests/CartTests.cs:3  in CartTests.Sums: int Sums(Cart cart) => cart.Total();\n", underTests.Content,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Mentioned outside code", underTests.Content, StringComparison.Ordinal);
        Assert.Contains("Used in 1 place (in *Tests.cs):\n  tests/CartTests.cs:3", byGlob.Content, StringComparison.Ordinal);
        Assert.Contains("Total: defined src/Cart.cs:3  method Cart.Total  public int Total()\n  used in 1 place (under tests, in *.cs), most in tests/CartTests.cs (1)\n",
            several.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Price", null, "*.yaml", 1, "data/shop.yaml-1- items:\ndata/shop.yaml:2:   Price: 10")]
    [InlineData("Price", "docs/guide.md", null, 0, "docs/guide.md:1: Price is per piece.\n")]
    [InlineData("Price", "src/Order.cs", null, 1, "src/Order.cs-4-     {\nsrc/Order.cs:5:         return new Price(1).Value;\n")]
    public async Task Text_files_and_uses_searched_with_context_keep_their_plain_lines(string pattern, string? path, string? glob, int context, string start)
    {
        workspace.With("src/Price.cs", "class Price\n{\n    public int Value;\n}\n");
        workspace.With("src/Order.cs", "class Order\n{\n    int Cost()\n    {\n        return new Price(1).Value;\n    }\n}\n");
        workspace.With("data/shop.yaml", "items:\n  Price: 10\n");
        workspace.With("docs/guide.md", "Price is per piece.\n");
        var input = new JsonObject { ["pattern"] = pattern, ["context"] = context };
        if (path is not null)
        {
            input["path"] = path;
        }

        if (glob is not null)
        {
            input["glob"] = glob;
        }

        var found = await Grep(input, cards: true);

        Assert.StartsWith(start, found.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("symbol card", found.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Price", "src/Price.cs")]
    [InlineData("class Price", "src/Order.cs")]
    [InlineData("Price", null)]
    public async Task A_name_searched_with_context_where_it_is_defined_or_as_a_declaration_gets_its_card(string pattern, string? path)
    {
        workspace.With("src/Price.cs", "class Price\n{\n    public int Value;\n}\n");
        workspace.With("src/Order.cs", "class Order\n{\n    int Cost() => new Price(1).Value;\n}\n");
        var input = new JsonObject { ["pattern"] = pattern, ["context"] = 2 };
        if (path is not null)
        {
            input["path"] = path;
        }

        var found = await Grep(input, cards: true);

        Assert.StartsWith("Price: symbol card.", found.Content, StringComparison.Ordinal);
        Assert.Contains("--- src/Price.cs:1-4  class Price\n", found.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_with_context_gets_its_card_with_the_definitions_lines()
    {
        workspace.With("src/Cart.cs", "class Cart\n{\n    /// <summary>Sums it.</summary>\n    public int Total() => 1;\n}\n");
        workspace.With("src/Till.cs", "class Till\n{\n    int Ring(Cart cart)\n    {\n        return cart.Total();\n    }\n}\n");

        var one = await Grep(new JsonObject { ["pattern"] = "Total", ["context"] = 5 }, cards: true);
        var several = await Grep(new JsonObject { ["pattern"] = "Total|Ring", ["context"] = 2 }, cards: true);
        var small = await Grep(new JsonObject { ["pattern"] = "Total", ["context"] = 5 }, new GrepOptions { BudgetChars = 300 }, cards: true);
        var plain = await Grep(new JsonObject { ["pattern"] = "Total" }, cards: true);
        var patterns = await Grep(new JsonObject { ["pattern"] = "Total", ["more_patterns"] = new JsonArray("Ring"), ["context"] = 2 }, cards: true);

        // Every pattern's card keeps the lines it shows for the run's memory.
        Assert.Equal(["src/Cart.cs", "src/Till.cs"], patterns.Lines.Select(l => l.Path));

        Assert.StartsWith("Total: symbol card.", one.Content, StringComparison.Ordinal);
        Assert.EndsWith("--- src/Cart.cs:3-4  method Cart.Total\n3\t    /// <summary>Sums it.</summary>\n4\t    public int Total() => 1;\n", one.Content,
            StringComparison.Ordinal);
        Assert.Equal(("src/Cart.cs", 3, 2), (one.Lines.Single().Path, one.Lines.Single().First, one.Lines.Single().Lines.Count));
        Assert.Contains("--- src/Till.cs:3-6  method Till.Ring\n3\t    int Ring(Cart cart)\n", several.Content, StringComparison.Ordinal);
        Assert.Contains("--- src/Cart.cs:3-4  method Cart.Total\n", several.Content, StringComparison.Ordinal);
        Assert.EndsWith("[left out, over one answer's size: read {\"path\": \"src/Cart.cs\", \"symbol\": \"Cart.Total\"}]\n", small.Content, StringComparison.Ordinal);
        Assert.Empty(small.Lines);
        Assert.DoesNotContain("---", plain.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writes_true_says_where_a_name_is_changed_and_who_calls_the_changers()
    {
        workspace.With("src/Player.cs", "class Player\n{\n    int level;\n    void Up() { level++; }\n    void Reset() { level = 0; }\n}\n");
        workspace.With("src/Game.cs", "class Game\n{\n    void Tick(Player p) { p.Up(); }\n}\n");

        var writes = await Grep(new JsonObject { ["pattern"] = "level", ["writes"] = true }, cards: true);
        var elsewhere = await Grep(new JsonObject { ["pattern"] = "level", ["writes"] = true, ["glob"] = "Game.cs" }, cards: true);
        var pattern = await Grep(new JsonObject { ["pattern"] = "lev.l", ["writes"] = true }, cards: true);
        var unindexed = await Grep(new JsonObject { ["pattern"] = "level", ["writes"] = true });

        Assert.StartsWith("Writes of level (2 lines):\n  src/Player.cs:4  in Player.Up  `void Up() { level++; }`\n  src/Player.cs:5  in Player.Reset", writes.Content,
            StringComparison.Ordinal);
        Assert.Contains("Player.Up (writes at src/Player.cs:4): 1 call\n    src/Game.cs:3  in Game.Tick  `void Tick(Player p) { p.Up(); }`", writes.Content,
            StringComparison.Ordinal);
        Assert.StartsWith("nothing in code (in Game.cs) changes level", elsewhere.Content, StringComparison.Ordinal);
        Assert.True(pattern.IsError);
        Assert.Contains("take one name", pattern.Content, StringComparison.Ordinal);
        Assert.True(unindexed.IsError);
    }

    [Fact]
    public async Task Arguments_keep_the_uses_that_call_with_that_many()
    {
        workspace.With("src/Math.cs", "class Math\n{\n    int Add(int a) => a;\n    int Add(int a, int b) => a + b;\n    int Both() => Add(1) + Add(1, 2);\n    int Two() => Add(3, 4);\n}\n");

        var two = await Grep(new JsonObject { ["pattern"] = "Add", ["arguments"] = 2 }, cards: true);
        var all = await Grep(new JsonObject { ["pattern"] = "Add" }, cards: true);

        Assert.Contains("Used by calls with 2 arguments in 2 places:\n  src/Math.cs:5  in Math.Both: int Both() => Add(1) + Add(1, 2);\n  src/Math.cs:6  in Math.Two",
            two.Content, StringComparison.Ordinal);
        Assert.Contains("Used in 3 places:", all.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_qualified_name_s_card_shows_its_uses_and_not_those_on_another_type()
    {
        workspace.With("src/Shop.cs", """
            class Cart
            {
                /// <summary>Sums the cart.</summary>
                public int Total() => 1;
            }

            class Shelf
            {
                public int Total() => 2;
            }

            class Till
            {
                void Ring(Cart cart, Shelf shelf)
                {
                    var a = cart.Total();
                    var b = shelf.Total();
                }
            }
            """);

        var qualified = await Grep(new JsonObject { ["pattern"] = "Cart.Total" }, cards: true);
        var bare = await Grep(new JsonObject { ["pattern"] = "Total" }, cards: true);
        var several = await Grep(new JsonObject { ["pattern"] = "Cart.Total|Shelf.Total" }, cards: true);

        Assert.Contains("Defined (1):\n  src/Shop.cs:4  method Cart.Total  public int Total()  // Sums the cart.\n", qualified.Content);
        Assert.Contains("Used in 1 place:\n  src/Shop.cs:16  in Till.Ring: var a = cart.Total();\n", qualified.Content);
        Assert.Contains("Used in 2 places:", bare.Content);
        Assert.Contains("Cart.Total: defined src/Shop.cs:4  method Cart.Total  public int Total()  // Sums the cart.\n  used in 1 place, most in src/Shop.cs (1)\n", several.Content);
        Assert.Contains("Shelf.Total: defined src/Shop.cs:9  method Shelf.Total  public int Total()\n  used in 1 place, most in src/Shop.cs (1)\n", several.Content);
    }

    [Fact]
    public async Task Several_names_get_a_short_card_each_and_unknown_names_fall_back_to_lines()
    {
        workspace.With("src/Prices.cs", "class Prices\n{\n    int Total(int n) => n * 2;\n    int Tax() => Total(1);\n}\n");

        var multi = await Grep(new JsonObject { ["pattern"] = "class Prices|Total|Nothing" }, cards: true);
        var unknown = await Grep(new JsonObject { ["pattern"] = "Nothing" }, cards: true);
        var off = await Grep(new JsonObject { ["pattern"] = "Total" }, new GrepOptions { SymbolCards = false }, cards: true);

        Assert.Contains("Prices: defined src/Prices.cs:1-5", multi.Content);
        Assert.Contains("Total: defined src/Prices.cs:3", multi.Content);
        Assert.Contains("used in 1 place, most in src/Prices.cs (1)", multi.Content);
        Assert.Contains("Nothing: not defined in code", multi.Content);
        Assert.EndsWith("Read one whole with its doc comment: read {\"path\": \"src/Prices.cs\", \"symbol\": \"Prices\"}\n", multi.Content);
        Assert.Equal("no matches", unknown.Content);
        Assert.Equal("src/Prices.cs:3:     int Total(int n) => n * 2;\nsrc/Prices.cs:4:     int Tax() => Total(1);\n", off.Content);
    }

    [Fact]
    public async Task A_scope_with_a_lower_case_name_gets_a_card_and_ignore_case_searches_text()
    {
        workspace.With("src/player.cpp", "namespace game {\nclass Player {\n  int hp;\n};\n}\nvoid Hit(game::Player& p) { }\n");

        var scoped = await Grep(new JsonObject { ["pattern"] = "game::Player" }, cards: true);
        var anyCase = await Grep(new JsonObject { ["pattern"] = "player", ["ignore_case"] = true }, cards: true);

        Assert.StartsWith("game::Player: symbol card.", scoped.Content);
        Assert.DoesNotContain("symbol card", anyCase.Content);
        Assert.Contains("src/player.cpp:2: class Player {", anyCase.Content);
    }

    [Fact]
    public async Task An_outline_of_a_range_keeps_the_definitions_that_reach_into_it()
    {
        workspace.With("src/Cart.cs", "class Cart\n{\n    int A() => 1;\n    int B() => 2;\n    int C() => 3;\n}\n");

        var part = await new ReadTool(Files, code: Index()).InvokeAsync(new JsonObject { ["path"] = "src/Cart.cs", ["outline"] = true, ["start_line"] = 4, ["end_line"] = 4 }, Token);

        Assert.EndsWith("]\n1-6  class Cart\n4-4    method int B()\n", part.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_outline_shows_signatures_nested_under_their_types_and_summaries_as_far_as_they_fit()
    {
        workspace.With("src/Cart.cs", """
            namespace Shop
            {
                /// <summary>A cart of items.</summary>
                public sealed class Cart
                {
                    /// <summary>Sums the prices of every item in the cart and rounds the total down.</summary>
                    public decimal Total(IReadOnlyList<Item> items, int round = 2) => 0;
                }
            }
            """);
        async Task<string> Symbols(int lineChars)
        {
            var outline = await new ReadTool(Files, code: Index(), options: new ReadOptions { OutlineLineChars = lineChars })
                .InvokeAsync(new JsonObject { ["path"] = "src/Cart.cs", ["outline"] = true }, Token);
            return outline.Content[(outline.Content.IndexOf("]\n", StringComparison.Ordinal) + 2)..];
        }

        var whole = await Symbols(0);
        var narrow = await Symbols(110);
        var tight = await Symbols(40);

        Assert.Equal(
            "1-9  namespace Shop\n"
            + "4-8    public sealed class Cart  // A cart of items.\n"
            + "7-7      method public decimal Total(IReadOnlyList<Item> items, int round = 2)  // Sums the prices of every item in the cart and rounds the total down.\n",
            whole);
        Assert.Contains("7-7      method public decimal Total(IReadOnlyList<Item> items, int round = 2)  // Sums the prices of every\u2026\n", narrow);
        Assert.Contains("4-8    public sealed class Cart  // A\u2026\n", tight);
        Assert.Contains("7-7      method public decimal Total(IR\u2026\n", tight);
        Assert.All(tight.Split('\n'), line => Assert.True(line.Length <= 40, line));
    }

    [Fact]
    public async Task Multi_file_grep_skips_binary_extensions_and_hint_probe_stops_early()
    {
        workspace.With("src/empty.cs", "class Empty {}\n");
        workspace.With("build/app.pdb", "needle inside a binary artifact\n");
        // 300 files so the hint probe spans more than one 256-file chunk; the first 20 match.
        for (var i = 0; i < 300; i++)
        {
            workspace.With($"many/f{i:D3}.txt", i < 20 ? "needle\n" : "other\n");
        }

        var tracked = new CountingFiles(Files);
        var outcome = await new GrepTool(tracked).InvokeAsync(new JsonObject { ["pattern"] = "needle", ["path"] = "src/empty.cs" }, Token);

        Assert.Equal("no matches", outcome.Content);
        Assert.DoesNotContain("build/app.pdb", tracked.ReadPaths);
        // Past the 13th matching file in chunk 0, the second chunk (f256..f299) is never read.
        Assert.DoesNotContain("many/f299.txt", tracked.ReadPaths);
    }

    private sealed class CountingFiles(Vise.Abstractions.Work.IWorkspaceFiles inner) : Vise.Abstractions.Work.IWorkspaceFiles
    {
        private readonly System.Collections.Concurrent.ConcurrentBag<string> reads = [];

        public IReadOnlyCollection<string> ReadPaths => reads;

        public string DisplayRoot => inner.DisplayRoot;
        public string Normalize(string? path) => inner.Normalize(path);
        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public bool Hidden(string path) => inner.Hidden(path);
        public IEnumerable<string> Files(string directory) => inner.Files(directory);
        public byte[] Read(string path)
        {
            reads.Add(path);
            return inner.Read(path);
        }
        public void Write(string path, byte[] content) => inner.Write(path, content);
        public void Delete(string path) => inner.Delete(path);
    }
}
