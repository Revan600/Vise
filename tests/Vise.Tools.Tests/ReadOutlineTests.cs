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

/// <summary>read with outline: what a file holds, whatever its size.</summary>
public sealed class ReadOutlineTests : IDisposable
{
    private readonly TempWorkspace workspace = new TempWorkspace()
        .With("src/Cart.cs", "namespace Shop;\n\n/// <summary>A cart.</summary>\npublic sealed class Cart\n{\n    public int Count;\n\n    public decimal Total()\n    {\n        return 0;\n    }\n}\n")
        .With("docs/guide.md", "# Guide\nintro\n## Prices\nrule\n## Other\nx\n")
        .With("shop.yaml", "name: shop\nprices:\n  bulk: 0.9\n  rules:\n    - a\n")
        .With("notes.txt", "one\ntwo\n");

    public void Dispose() => workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DirectoryFiles Files => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    private Task<ToolOutcome> Read(JsonObject input)
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var files = Files;
        var tree = new TreeIndex([.. files.Files("").Where(p => catalog.ForFile(p) is not null).Select(p => builder.Parse(p, "h", files.Read(p), catalog.ForFile(p)!))]);
        var code = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p => files.FileExists(p) ? files.Read(p) : null, builder);
        return new ReadTool(files, code: code).InvokeAsync(input, Token);
    }

    private static string Body(ToolOutcome outcome) => outcome.Content[(outcome.Content.IndexOf('\n') + 1)..];

    [Fact]
    public async Task The_outline_of_code_shows_its_definitions_nested_and_how_to_read_one()
    {
        var outline = await Read(new JsonObject { ["path"] = "src/Cart.cs", ["outline"] = true });
        var part = await Read(new JsonObject { ["path"] = "src/Cart.cs", ["outline"] = true, ["start_line"] = 9, ["end_line"] = 9 });

        Assert.Equal(
            "[its outline with line numbers; read a definition whole with its doc comment by symbol (read {\"path\": \"src/Cart.cs\", \"symbol\": "
            + "\"Shop.Cart.Total\"}), other lines by start_line and end_line]\n"
            + "1-1  namespace Shop\n4-12  public sealed class Cart  // A cart.\n6-6    field public int Count\n8-11    method public decimal Total()\n",
            Body(outline));
        Assert.EndsWith("]\n4-12  public sealed class Cart  // A cart.\n8-11    method public decimal Total()\n", part.Content, StringComparison.Ordinal);
        Assert.Empty(outline.Shown);
        Assert.Empty(outline.Lines);
    }

    [Fact]
    public async Task The_outline_of_markdown_shows_its_sections_with_their_sizes()
    {
        var outline = await Read(new JsonObject { ["path"] = "docs/guide.md", ["outline"] = true });

        Assert.Equal(
            "[its outline with line numbers; read a part whole by section (read {\"path\": \"docs/guide.md\", \"section\": \"Prices\"}), other lines "
            + "by start_line and end_line]\n1-6 (0.1 KB)  # Guide\n3-4 (0.1 KB)  ## Prices\n5-6 (0.1 KB)  ## Other\n",
            Body(outline));
    }

    [Fact]
    public async Task The_read_call_an_outline_shows_stays_valid_json_with_quotes_in_a_heading()
    {
        workspace.With("docs/hot.md", "# Top\n## \"Hot\" path \\ fast\nx\n");

        var outline = await Read(new JsonObject { ["path"] = "docs/hot.md", ["outline"] = true });
        var start = outline.Content.IndexOf("read {", StringComparison.Ordinal) + "read ".Length;
        var call = JsonNode.Parse(outline.Content[start..(outline.Content.IndexOf('}', start) + 1)])!;

        Assert.Equal("\"Hot\" path \\ fast", call["section"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, "1\tname: shop\n2\tprices\n3\t  bulk: 0.9\n4\t  rules\n")]
    [InlineData(1, "1\tname: shop\n2\tprices\n")]
    public async Task The_outline_of_yaml_shows_its_keys_and_values_to_a_depth(int? depth, string expected)
    {
        var input = new JsonObject { ["path"] = "shop.yaml", ["outline"] = true };
        if (depth is { } d)
        {
            input["depth"] = d;
        }

        var outline = await Read(input);

        Assert.EndsWith("]\n" + expected, outline.Content, StringComparison.Ordinal);
        Assert.Contains($"keys down to depth {depth ?? 2} with short values", outline.Content, StringComparison.Ordinal);
        // Keys with their values are most of what the file says: it counts as read.
        Assert.Equal(["shop.yaml"], outline.Shown);
    }

    [Fact]
    public async Task An_outline_of_plain_text_samples_its_lines_and_comes_with_no_symbol_or_section()
    {
        var plain = await Read(new JsonObject { ["path"] = "notes.txt", ["outline"] = true });
        var both = await Read(new JsonObject { ["path"] = "src/Cart.cs", ["outline"] = true, ["symbol"] = "Total" });

        Assert.EndsWith("]\n1\tone\n", plain.Content, StringComparison.Ordinal);
        Assert.True(both.IsError);
        Assert.Contains("give one of symbol, section, outline or start_line/end_line", both.Content, StringComparison.Ordinal);
    }
}
