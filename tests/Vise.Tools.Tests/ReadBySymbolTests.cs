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

/// <summary>read by symbol (one definition with its doc comment), by section (one Markdown heading), and the hint of a range cut inside a function.</summary>
public sealed class ReadBySymbolTests : IDisposable
{
    private const string Cart = """
        namespace Shop;

        public sealed class Cart
        {
            private int count;

            /// <summary>Sums the cart.</summary>
            [Pure]
            public decimal Total()
            {
                var sum = 0m;
                return sum;
            }

            public void Add(int item) { }

            public void Add(int item, int times) { }
        }

        public sealed class Shelf
        {
            public decimal Total() => 0;
        }
        """;

    private readonly TempWorkspace workspace = new();

    public ReadBySymbolTests() => workspace.With("src/Cart.cs", Cart).With("docs/guide.md", "# Guide\nintro\n## Prices\nrule\n### Bulk\nten\n## Other\nx\n## prices\ny\n");

    public void Dispose() => workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DirectoryFiles Files => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    private CodeIndex Index(params string[] externalMounts)
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var files = Files;
        var tree = new TreeIndex([.. files.Files("").Where(p => catalog.ForFile(p) is not null).Select(p => builder.Parse(p, "h", files.Read(p), catalog.ForFile(p)!))]);
        return new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p => files.FileExists(p) ? files.Read(p) : null, builder, externalMounts);
    }

    private Task<ToolOutcome> Read(JsonObject input, bool indexed = true) => new ReadTool(Files, code: indexed ? Index() : null).InvokeAsync(input, Token);

    private static JsonObject At(string path, string key, object value) =>
        new() { ["path"] = path, [key] = value is int n ? JsonValue.Create(n) : JsonValue.Create((string)value) };

    [Fact]
    public void The_keys_of_a_read_target_are_what_its_schema_takes()
    {
        var properties = new ReadTool(Files).Schema.InputSchema["properties"]!.AsObject();
        var item = properties["more"]!["items"]!["properties"]!.AsObject();

        Assert.Equal(ReadTool.TargetKeys, item.Select(p => p.Key));
        Assert.Equal(ReadTool.TargetKeys.Append("more"), properties.Select(p => p.Key));
    }

    [Fact]
    public void A_definition_starts_at_its_doc_comment_and_attributes()
    {
        var total = Index().File("src/Cart.cs")!.Definitions.First(d => d.Qualified == "Shop.Cart.Total");

        Assert.Equal((7, 9, 13), (total.FirstLine, total.Line, total.EndLine));
    }

    [Fact]
    public async Task A_symbol_reads_its_definition_whole_with_its_doc_comment()
    {
        var byQualified = await Read(At("src/Cart.cs", "symbol", "Cart.Total"));
        var byWholeName = await Read(At("src/Cart.cs", "symbol", "Shop.Shelf.Total"));

        Assert.Equal(
            "src/Cart.cs (23 lines, " + Cart.Length + " bytes)\n7\t    /// <summary>Sums the cart.</summary>\n8\t    [Pure]\n9\t    public decimal Total()\n"
            + "10\t    {\n11\t        var sum = 0m;\n12\t        return sum;\n13\t    }\n",
            byQualified.Content.Replace("\r", "", StringComparison.Ordinal));
        Assert.True(byQualified.LinesOnly);
        Assert.Equal(("src/Cart.cs", 7, 7), (byQualified.Lines.Single().Path, byQualified.Lines.Single().First, byQualified.Lines.Single().Lines.Count));
        Assert.EndsWith("22\t    public decimal Total() => 0;\n", byWholeName.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_outline_shows_how_to_read_a_method_whole_by_its_symbol()
    {
        var outline = await new ReadTool(Files, code: Index(), options: new ReadOptions { OutlineOverChars = 100 }).InvokeAsync(new JsonObject { ["path"] = "src/Cart.cs" }, Token);

        // Not the namespace of one line nor the class that holds the rest: the first method with a body.
        Assert.Contains("read a definition whole with its doc comment by symbol (read {\"path\": \"src/Cart.cs\", \"symbol\": \"Shop.Cart.Total\"}), "
            + "other lines by start_line and end_line", outline.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_several_definitions_share_reads_them_all_with_their_names()
    {
        var both = await Read(At("src/Cart.cs", "symbol", "Add"));

        Assert.Contains("[method Shop.Cart.Add]\n15\t    public void Add(int item) { }\n[method Shop.Cart.Add]\n17\t", both.Content, StringComparison.Ordinal);
        Assert.False(both.LinesOnly);
        Assert.Equal([15, 17], both.Lines.Select(l => l.First));
    }

    [Fact]
    public async Task More_definitions_of_a_name_than_one_read_holds_answer_with_their_outline()
    {
        workspace.With("src/Many.cs", "class Many\n{\n" + string.Concat(Enumerable.Range(1, 3).Select(n => $"    void Run({n})\n    {{\n{new string('\n', 200)}    }}\n")) + "}\n");

        var many = await Read(At("src/Many.cs", "symbol", "Run"));

        Assert.False(many.IsError);
        Assert.StartsWith("src/Many.cs (", many.Content, StringComparison.Ordinal);
        Assert.Equal(
            "[3 definitions match Run, 609 lines in all: read one by its qualified name or its lines]\n"
            + "3-205  method void Run(1)\n206-408  method void Run(2)\n409-611  method void Run(3)\n",
            many.Content[(many.Content.IndexOf('\n') + 1)..]);
        Assert.Empty(many.Lines);
    }

    [Theory]
    [InlineData("Totl", "Shop.Cart.Total")]
    [InlineData("Count", "Shop.Cart.count")]
    public async Task An_unknown_symbol_is_an_error_naming_the_closest_definitions(string asked, string first)
    {
        var missing = await Read(At("src/Cart.cs", "symbol", asked));

        Assert.True(missing.IsError);
        Assert.Contains($"no definition {asked} in src/Cart.cs; the closest it has: {first}", missing.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_symbol_without_a_path_is_found_wherever_the_code_defines_it()
    {
        workspace.With("third_party/lib/Other.cs", "class Other\n{\n    int Total() => 1;\n}\n");
        var tool = new ReadTool(Files, code: Index("third_party/lib"));

        var one = await tool.InvokeAsync(new JsonObject { ["symbol"] = "Cart.Total" }, Token);
        var both = await tool.InvokeAsync(new JsonObject { ["symbol"] = "Total" }, Token);
        var missing = await tool.InvokeAsync(new JsonObject { ["symbol"] = "Totl" }, Token);
        var unindexed = await Read(new JsonObject { ["symbol"] = "Total" }, indexed: false);

        Assert.Equal("src/Cart.cs (23 lines)  method Shop.Cart.Total\n7\t    /// <summary>Sums the cart.</summary>\n8\t    [Pure]\n9\t    public decimal Total()\n"
            + "10\t    {\n11\t        var sum = 0m;\n12\t        return sum;\n13\t    }\n", one.Content);
        Assert.True(one.LinesOnly);
        Assert.Equal(["src/Cart.cs"], one.Shown);
        // Reference trees are no part of the work's code: the copy under the mount stays out.
        Assert.Contains("src/Cart.cs (23 lines)  method Shop.Cart.Total\n7\t", both.Content, StringComparison.Ordinal);
        Assert.EndsWith("src/Cart.cs (23 lines)  method Shop.Shelf.Total\n22\t    public decimal Total() => 0;\n", both.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("third_party/lib/", both.Content, StringComparison.Ordinal);
        Assert.False(both.LinesOnly);
        Assert.True(missing.IsError);
        Assert.Contains("no definition Totl in the code; the closest names: Total", missing.Content, StringComparison.Ordinal);
        Assert.True(unindexed.IsError);
        // Defined only in a reference tree: the tree's definition is the answer.
        Assert.StartsWith("third_party/lib/Other.cs (4 lines)  method Other.Total\n3\t", (await tool.InvokeAsync(new JsonObject { ["symbol"] = "Other.Total" }, Token)).Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Definitions_in_files_the_tools_may_not_read_are_left_out_without_a_failure()
    {
        var hidden = new HiddenFiles(Files, new HashSet<string>(["src/Cart.cs"], StringComparer.Ordinal));

        var read = await new ReadTool(hidden, code: Index()).InvokeAsync(new JsonObject { ["symbol"] = "Cart.Total" }, Token);
        var card = await new GrepTool(hidden, null, Index()).InvokeAsync(new JsonObject { ["pattern"] = "Total", ["context"] = 2 }, Token);

        Assert.True(read.IsError);
        Assert.StartsWith("no definition Cart.Total in the code", read.Content, StringComparison.Ordinal);
        Assert.False(card.IsError);
        Assert.DoesNotContain("--- src/Cart.cs", card.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Sums the cart", card.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task More_definitions_of_a_name_in_the_tree_than_one_read_holds_answer_with_their_outline()
    {
        workspace.With("src/Many.cs", "class Many\n{\n" + string.Concat(Enumerable.Range(1, 3).Select(n => $"    void Run({n})\n    {{\n{new string('\n', 200)}    }}\n")) + "}\n");

        var many = await Read(new JsonObject { ["symbol"] = "Run" });

        Assert.Equal("[3 definitions match Run, 609 lines in all: read one with its path, or by a qualified name]\nsrc/Many.cs\n"
            + "3-205  method void Run(1)\n206-408  method void Run(2)\n409-611  method void Run(3)\n", many.Content);
        Assert.Empty(many.Lines);
    }

    [Fact]
    public async Task A_symbol_needs_an_index_and_never_comes_with_a_range()
    {
        var unindexed = await Read(At("src/Cart.cs", "symbol", "Total"), indexed: false);
        var both = await Read(new JsonObject { ["path"] = "src/Cart.cs", ["symbol"] = "Total", ["start_line"] = 1 });

        Assert.True(unindexed.IsError);
        Assert.Contains("no definitions are known", unindexed.Content, StringComparison.Ordinal);
        Assert.True(both.IsError);
        Assert.Contains("give one of symbol, section, outline or start_line/end_line", both.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Targets_left_for_another_call_say_which_symbol_or_section_they_asked()
    {
        var more = new JsonArray([.. Enumerable.Range(1, ReadTool.MaxTargets - 1).Select(_ => (JsonNode)At("src/Cart.cs", "symbol", "count"))]);
        more.Add(At("src/Cart.cs", "symbol", "Cart.Total"));
        more.Add(At("docs/guide.md", "section", "Other"));
        more.Add(new JsonObject { ["path"] = "src/Cart.cs", ["start_line"] = 1, ["end_line"] = 2 });

        var read = await Read(new JsonObject { ["path"] = "src/Cart.cs", ["symbol"] = "count", ["more"] = more });

        Assert.Contains(": src/Cart.cs symbol Cart.Total; docs/guide.md section Other; src/Cart.cs:1-2; ask for them in another call]", read.Content,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_section_reads_the_lines_under_a_heading_of_any_case()
    {
        var prices = await Read(At("docs/guide.md", "section", "## PRICES"));
        var other = await Read(At("docs/guide.md", "section", "other"));
        var missing = await Read(At("docs/guide.md", "section", "Nope"));

        Assert.EndsWith(")\n3\t## Prices\n4\trule\n5\t### Bulk\n6\tten\n[1 more sections titled PRICES, at lines 9]\n", prices.Content, StringComparison.Ordinal);
        Assert.False(prices.LinesOnly);
        Assert.EndsWith(")\n7\t## Other\n8\tx\n", other.Content, StringComparison.Ordinal);
        Assert.True(other.LinesOnly);
        Assert.True(missing.IsError);
        Assert.Contains("no section Nope in docs/guide.md; its headings: Guide | Prices | Bulk | Other | prices", missing.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(161)]
    [InlineData(150)]
    [InlineData(90)]
    [InlineData(70)]
    [InlineData(10)]
    public void An_outline_over_its_budget_shortens_every_line_alike_but_never_past_a_name(int budget)
    {
        var definitions = new[]
        {
            new Vise.CodeIntel.Engine.Definition("class", "Cart", "Cart", 3, 9, Signature: "public sealed class Cart", Summary: "A cart of items."),
            new Vise.CodeIntel.Engine.Definition("method", "Total", "Cart.Total", 5, 9, Signature: "public decimal Total(IReadOnlyList<Item> items, int round = 2)",
                Summary: "Sums the cart and rounds it."),
        };
        string[] whole =
        [
            "3-9  public sealed class Cart  // A cart of items.",
            "5-9    method public decimal Total(IReadOnlyList<Item> items, int round = 2)  // Sums the cart and rounds it.",
        ];

        var outline = Outlines.Code(definitions, 0, budgetChars: budget);

        // 161 is what the whole outline takes; 70 leaves no room past the names, 10 not even for them.
        if (budget is 0 or 161)
        {
            Assert.Equal(whole, outline);
        }
        else if (budget <= 70)
        {
            Assert.Equal(["3-9  public sealed class Cart", "5-9    method public decimal Total…"], outline);
        }
        else
        {
            var total = outline.Sum(l => l.Length + 1);
            Assert.InRange(total, budget - 9, budget);
        }

        Assert.StartsWith("3-9  public sealed class Cart", outline[0], StringComparison.Ordinal);
        Assert.StartsWith("5-9    method public decimal Total", outline[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(9, 11, "[method Shop.Cart.Total continues to line 13 (2 more lines); read on with start_line 12, end_line 13]")]
    [InlineData(9, 13, null)]
    [InlineData(4, 5, null)]
    [InlineData(1, 6, null)]
    public async Task A_range_that_stops_inside_a_function_says_where_it_ends(int start, int end, string? hint)
    {
        var read = await Read(new JsonObject { ["path"] = "src/Cart.cs", ["start_line"] = start, ["end_line"] = end });

        Assert.EndsWith($"{end}\t{Cart.Split('\n')[end - 1].TrimEnd('\r')}\n{(hint is null ? "" : hint + "\n")}", read.Content, StringComparison.Ordinal);
        Assert.Equal(hint is null, read.LinesOnly);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1000)]
    public async Task A_read_stopped_by_the_line_limit_inside_a_function_says_where_it_ends(int? end)
    {
        workspace.With("src/Long.cs", "class Long\n{\n    void Run()\n    {\n" + string.Concat(Enumerable.Repeat("        Step();\n", 450)) + "    }\n}\n");
        var input = new JsonObject { ["path"] = "src/Long.cs", ["start_line"] = 1 };
        if (end is { } e)
        {
            input["end_line"] = e;
        }

        var read = await Read(input);

        Assert.EndsWith(
            $"{ReadTool.MaxLines}\t        Step();\n[stopped at line {ReadTool.MaxLines}; read on with start_line {ReadTool.MaxLines + 1}]\n"
            + $"[method Long.Run continues to line 455 ({455 - ReadTool.MaxLines} more lines); read on with start_line {ReadTool.MaxLines + 1}, end_line 455]\n",
            read.Content, StringComparison.Ordinal);
    }
}
