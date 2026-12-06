using System.Text;
using System.Text.Json.Nodes;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.TestSupport;
using Vise.Tools.Code;
using Vise.Tools.Docs;
using Vise.Workspace;

namespace Vise.Tools.Tests;

public sealed class DocsAndWritersTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DirectoryFiles Files => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    [Fact]
    public async Task Markdown_outline_and_section()
    {
        workspace.With("README.md", "# Shop\nintro\n## Pricing\nrule\n### Bulk\nten\n## Other\nx\n");

        var outline = await new MarkdownOutlineTool(Files).InvokeAsync(new JsonObject { ["path"] = "README.md" }, Token);
        var section = await new MarkdownSectionTool(Files).InvokeAsync(new JsonObject { ["path"] = "README.md", ["heading"] = "## Pricing" }, Token);
        var missing = await new MarkdownSectionTool(Files).InvokeAsync(new JsonObject { ["path"] = "README.md", ["heading"] = "Nope" }, Token);

        Assert.Equal("1-8 (0.1 KB)  # Shop\n3-6 (0.1 KB)  ## Pricing\n5-6 (0.1 KB)  ### Bulk\n7-8 (0.1 KB)  ## Other\n", outline.Content);
        Assert.Equal("## Pricing\nrule\n### Bulk\nten\n", section.Content);
        Assert.True(missing.IsError);
        Assert.Contains("Shop | Pricing | Bulk | Other", missing.Content);
    }

    [Fact]
    public async Task Yaml_outline_to_a_depth()
    {
        workspace.With("cfg.yaml", "name: shop\nprices:\n  bulk: 10\n  rates:\n    - 0.1\n    - 0.2\nbroken: [\n");
        workspace.With("ok.yaml", "name: shop\nprices:\n  bulk: 10\n  rates:\n    - 0.1\n");

        var two = await new YamlOutlineTool(Files).InvokeAsync(new JsonObject { ["path"] = "ok.yaml" }, Token);
        var three = await new YamlOutlineTool(Files).InvokeAsync(new JsonObject { ["path"] = "ok.yaml", ["depth"] = 3 }, Token);
        var broken = await new YamlOutlineTool(Files).InvokeAsync(new JsonObject { ["path"] = "cfg.yaml" }, Token);

        Assert.Equal("1\tname: shop\n2\tprices\n3\t  bulk: 10\n4\t  rates\n", two.Content);
        Assert.EndsWith("4\t  rates\n5\t    [0]: 0.1\n", three.Content);
        Assert.True(broken.IsError);
    }

    [Fact]
    public async Task Writers_lists_only_the_places_that_change_a_name()
    {
        const string code = "class Player {\n  int level;\n  void Up() { level++; level += 2; if (level == 3) Log(level); }\n  void Set(int v) { level = v; levels[level] = 1; }\n};\n";
        workspace.With("p.cpp", code);
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([builder.Parse("p.cpp", "h", Encoding.UTF8.GetBytes(code), catalog.ForFile("p.cpp")!)]);
        var index = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), _ => Encoding.UTF8.GetBytes(code), builder);

        var writers = await new WritersTool(Files, index).InvokeAsync(new JsonObject { ["name"] = "level" }, Token);

        Assert.StartsWith("Writes of level (3 lines):\n", writers.Content);
        Assert.Contains("  p.cpp:3  in Player::Up  `void Up() { level++; level += 2; if (level == 3) Log(level); }`\n", writers.Content);
        Assert.Contains("  p.cpp:4  in Player::Set  `void Set(int v) { level = v; levels[level] = 1; }`\n", writers.Content);
    }

    [Fact]
    public async Task Writers_names_who_calls_each_writing_function_and_looks_through_a_short_wrapper()
    {
        const string code = "class Player {\n  int level;\n  void Up() { level++; }\n  void Bump() { Up(); }\n};\nvoid Tick(Player p) {\n  p.Bump();\n}\n";
        workspace.With("p.cpp", code);
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([builder.Parse("p.cpp", "h", Encoding.UTF8.GetBytes(code), catalog.ForFile("p.cpp")!)]);
        var index = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), _ => Encoding.UTF8.GetBytes(code), builder);

        var writers = await new WritersTool(Files, index).InvokeAsync(new JsonObject { ["name"] = "level" }, Token);

        Assert.Contains("  Player::Up (writes at p.cpp:3): 1 call\n    p.cpp:4  in Player::Bump  `void Bump() { Up(); }`\n", writers.Content);
        Assert.Contains("      Bump is a wrapper: 1 call\n        p.cpp:7  in Tick  `p.Bump();`\n", writers.Content);
    }

    private CodeIndex Index(string path, string code)
    {
        workspace.With(path, code);
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([builder.Parse(path, "h", Encoding.UTF8.GetBytes(code), catalog.ForFile(path)!)]);
        return new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), _ => Encoding.UTF8.GetBytes(code), builder);
    }

    [Fact]
    public async Task Writers_lists_a_wrapper_called_twice_once_and_no_class_as_a_writer()
    {
        const string code = "class Player {\n  int level = 0;\n  void Up() { level++; }\n  void Bump() { Up(); Up(); }\n};\nvoid Tick(Player p) {\n  p.Bump();\n}\n";

        var writers = await new WritersTool(Files, Index("p.cpp", code)).InvokeAsync(new JsonObject { ["name"] = "level" }, Token);

        Assert.Contains("      Bump is a wrapper: 1 call\n", writers.Content);
        Assert.Contains("      Bump is a wrapper: its calls are listed above\n", writers.Content);
        Assert.Contains("  p.cpp:2  `int level = 0;`\n", writers.Content);
        Assert.DoesNotContain("Player (writes at", writers.Content);
    }

    [Theory]
    [InlineData("::")]
    [InlineData("...")]
    public async Task Writers_takes_a_name_of_separators_only_without_a_crash(string name)
    {
        var writers = await new WritersTool(Files, Index("p.cpp", "int level;\n")).InvokeAsync(new JsonObject { ["name"] = name }, Token);

        Assert.False(writers.IsError);
    }
}
