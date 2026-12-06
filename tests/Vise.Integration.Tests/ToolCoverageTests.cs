using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Cli.Running;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.Review;
using Vise.TestSupport;
using Vise.Tools.Files;
using Vise.Tools.Edit;
using Vise.Tools.Registry;
using Vise.Workspace;

namespace Vise.Integration.Tests;

/// <summary>Tools and gates that had no test of their own: the registry's access, qualified uses, delete, rename and the review's form gate.</summary>
public sealed class ToolCoverageTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DirectoryFiles Files => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    [Fact]
    public void A_read_only_registry_holds_no_tool_that_writes()
    {
        var registry = new ToolRegistry([new DeleteTool(Files), new GrepTool(Files, null, Index())], ToolAccess.Read);

        Assert.Equal(["grep"], registry.Schemas.Select(s => s.Name));
        Assert.Null(registry.Find("delete"));
        Assert.NotNull(new ToolRegistry([new DeleteTool(Files)], ToolAccess.Write).Find("delete"));
    }

    [Fact]
    public async Task A_qualified_card_marks_the_uses_known_only_by_name()
    {
        workspace.With("a.cs", "class Cart\n{\n    int Total() => 1;\n    int Twice() => Total() * 2;\n}\nclass Use\n{\n    void Run(Cart c) { c.Total(); x.Total(); }\n}\n");

        var card = await new GrepTool(Files, null, Index()).InvokeAsync(new JsonObject { ["pattern"] = "Cart.Total" }, Token);
        var none = await new GrepTool(Files, null, Index()).InvokeAsync(new JsonObject { ["pattern"] = "Nowhere" }, Token);

        // In Cart itself and on a Cart receiver it is surely Cart.Total; on x it is only the same name.
        Assert.Contains("a.cs:4  in Cart.Twice: int Twice() => Total() * 2;\n", card.Content, StringComparison.Ordinal);
        Assert.Contains("a.cs:8  in Use.Run: void Run(Cart c) { c.Total(); x.Total(); }\n", card.Content, StringComparison.Ordinal);
        Assert.Contains("a.cs:8  in Use.Run (by name only): void Run(Cart c) { c.Total(); x.Total(); }\n", card.Content, StringComparison.Ordinal);
        Assert.StartsWith("no matches", none.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_takes_a_file_away_and_says_so_when_there_is_none()
    {
        workspace.With("a.txt", "x");
        var tool = new DeleteTool(Files);

        var deleted = await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt" }, Token);
        var again = await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt" }, Token);

        Assert.Equal("deleted a.txt", deleted.Content);
        Assert.False(File.Exists(Path.Combine(workspace.Root, "a.txt")));
        Assert.True(again.IsError);
        await Assert.ThrowsAsync<ToolInputException>(() => tool.InvokeAsync(new JsonObject { ["path"] = ".vise/vise.json" }, Token));
    }

    [Fact]
    public async Task Rename_moves_a_file_into_a_new_folder()
    {
        workspace.With("a.cs", "class A {}\n");

        var renamed = await new RenameTool(Files).InvokeAsync(new JsonObject { ["from"] = "a.cs", ["to"] = "src/b.cs" }, Token);

        Assert.False(renamed.IsError, renamed.Content);
        Assert.False(File.Exists(Path.Combine(workspace.Root, "a.cs")));
        Assert.Equal("class A {}\n", File.ReadAllText(Path.Combine(workspace.Root, "src", "b.cs")));
    }

    [Fact]
    public async Task The_review_form_gate_sends_back_a_reply_out_of_form_then_stops_after_its_retries()
    {
        var replies = 0;
        IReadOnlyList<string> Check(string reply, IReadOnlySet<string> opened) => reply == "good" ? [] : [$"problem {++replies}"];
        var gate = new AgentReviewer.FormGate(Check, new ReadTracker(new ToolRegistry([], ToolAccess.Read)));

        var verdicts = new List<Abstractions.Agent.GateVerdict>();
        for (var i = 0; i <= AgentReviewer.FormRetries; i++)
        {
            verdicts.Add(await gate.CheckAsync("bad", Token));
        }

        Assert.All(verdicts.Take(AgentReviewer.FormRetries), v => Assert.False(v.Passed || v.Stops));
        Assert.True(verdicts[^1].Stops);
        Assert.Equal([$"problem {AgentReviewer.FormRetries + 1}"], gate.Unresolved);
        Assert.True((await gate.CheckAsync("good", Token)).Passed);
        Assert.Empty(gate.Unresolved);
    }

    private CodeIndex Index()
    {
        var catalog = LanguageCatalog.BuiltIn();
        var builder = new IndexBuilder(catalog, SourceText.Utf8Only);
        var files = Directory.GetFiles(workspace.Root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(workspace.Root, f).Replace('\\', '/'), Bytes: File.ReadAllBytes(f))).ToList();
        var tree = new TreeIndex([.. files.Select(f => builder.Parse(f.Path, "h", f.Bytes, catalog.ForFile(f.Path)!))]);
        return new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(),
            p => File.Exists(Path.Combine(workspace.Root, p)) ? File.ReadAllBytes(Path.Combine(workspace.Root, p)) : null, builder);
    }
}
