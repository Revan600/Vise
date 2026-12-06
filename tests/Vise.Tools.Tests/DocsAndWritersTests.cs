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

/// <summary>What md_outline, md_section, yaml_outline and writers did, asked of read and grep.</summary>
public sealed class DocsAndWritersTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DirectoryFiles Files => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    private Task<ToolOutcome> Read(JsonObject input) => new ReadTool(Files).InvokeAsync(input, Token);

    private static string Body(ToolOutcome outcome) => outcome.Content[(outcome.Content.IndexOf("]\n", StringComparison.Ordinal) + 2)..];

    [Fact]
    public async Task Markdown_outline_and_section()
    {
        workspace.With("README.md", "# Shop\nintro\n## Pricing\nrule\n### Bulk\nten\n## Other\nx\n");

        var outline = await Read(new JsonObject { ["path"] = "README.md", ["outline"] = true });
        var section = await Read(new JsonObject { ["path"] = "README.md", ["section"] = "## Pricing" });
        var missing = await Read(new JsonObject { ["path"] = "README.md", ["section"] = "Nope" });

        Assert.Equal("1-8 (0.1 KB)  # Shop\n3-6 (0.1 KB)  ## Pricing\n5-6 (0.1 KB)  ### Bulk\n7-8 (0.1 KB)  ## Other\n", Body(outline));
        Assert.EndsWith(")\n3\t## Pricing\n4\trule\n5\t### Bulk\n6\tten\n", section.Content, StringComparison.Ordinal);
        Assert.True(missing.IsError);
        Assert.Contains("Shop | Pricing | Bulk | Other", missing.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Yaml_outline_to_a_depth()
    {
        workspace.With("cfg.yaml", "name: shop\nprices:\n  bulk: 10\n  rates:\n    - 0.1\n    - 0.2\nbroken: [\n");
        workspace.With("ok.yaml", "name: shop\nprices:\n  bulk: 10\n  rates:\n    - 0.1\n");

        var two = await Read(new JsonObject { ["path"] = "ok.yaml", ["outline"] = true });
        var three = await Read(new JsonObject { ["path"] = "ok.yaml", ["outline"] = true, ["depth"] = 3 });
        var broken = await Read(new JsonObject { ["path"] = "cfg.yaml", ["outline"] = true });

        Assert.Equal("1\tname: shop\n2\tprices\n3\t  bulk: 10\n4\t  rates\n", Body(two));
        Assert.EndsWith("4\t  rates\n5\t    [0]: 0.1\n", three.Content, StringComparison.Ordinal);
        // A file that is no valid YAML still says what is on its lines.
        Assert.Contains("not valid YAML at line", broken.Content, StringComparison.Ordinal);
        Assert.EndsWith("]\n1\tname: shop\n", broken.Content, StringComparison.Ordinal);
    }

    private CodeIndex Index(string path, string code)
    {
        workspace.With(path, code);
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([builder.Parse(path, "h", Encoding.UTF8.GetBytes(code), catalog.ForFile(path)!)]);
        return new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), _ => Encoding.UTF8.GetBytes(code), builder);
    }

    private Task<ToolOutcome> Writes(string name, string code) =>
        new GrepTool(Files, null, Index("p.cpp", code)).InvokeAsync(new JsonObject { ["pattern"] = name, ["writes"] = true }, Token);

    [Fact]
    public async Task Writers_lists_only_the_places_that_change_a_name()
    {
        var writers = await Writes("level", "class Player {\n  int level;\n  void Up() { level++; level += 2; if (level == 3) Log(level); }\n  void Set(int v) { level = v; levels[level] = 1; }\n};\n");

        Assert.StartsWith("Writes of level (3 lines):\n", writers.Content, StringComparison.Ordinal);
        Assert.Contains("  p.cpp:3  in Player::Up  `void Up() { level++; level += 2; if (level == 3) Log(level); }`\n", writers.Content, StringComparison.Ordinal);
        Assert.Contains("  p.cpp:4  in Player::Set  `void Set(int v) { level = v; levels[level] = 1; }`\n", writers.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writers_names_who_calls_each_writing_function_and_looks_through_a_short_wrapper()
    {
        var writers = await Writes("level", "class Player {\n  int level;\n  void Up() { level++; }\n  void Bump() { Up(); }\n};\nvoid Tick(Player p) {\n  p.Bump();\n}\n");

        Assert.Contains("  Player::Up (writes at p.cpp:3): 1 call\n    p.cpp:4  in Player::Bump  `void Bump() { Up(); }`\n", writers.Content, StringComparison.Ordinal);
        Assert.Contains("      Bump is a wrapper: 1 call\n        p.cpp:7  in Tick  `p.Bump();`\n", writers.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writers_lists_a_wrapper_called_twice_once_and_no_class_as_a_writer()
    {
        var writers = await Writes("level", "class Player {\n  int level = 0;\n  void Up() { level++; }\n  void Bump() { Up(); Up(); }\n};\nvoid Tick(Player p) {\n  p.Bump();\n}\n");

        Assert.Contains("      Bump is a wrapper: 1 call\n", writers.Content, StringComparison.Ordinal);
        Assert.Contains("      Bump is a wrapper: its calls are listed above\n", writers.Content, StringComparison.Ordinal);
        Assert.Contains("  p.cpp:2  `int level = 0;`\n", writers.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Player (writes at", writers.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("::")]
    [InlineData("...")]
    public async Task Writers_refuses_a_name_of_separators_only_without_a_crash(string name)
    {
        var writers = await Writes(name, "int level;\n");

        Assert.True(writers.IsError);
        Assert.Contains("take one name", writers.Content, StringComparison.Ordinal);
    }
}
