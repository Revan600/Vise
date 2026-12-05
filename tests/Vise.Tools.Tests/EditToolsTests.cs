using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.TestSupport;
using Vise.Tools.Edit;
using Vise.Workspace;
using Vise.Tools.Work;

namespace Vise.Tools.Tests;

public class EditToolsTests
{
    private static DirectoryFiles Sandbox(TempWorkspace workspace) => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Read(TempWorkspace workspace, string path) => File.ReadAllText(Path.Combine(workspace.Root, path));

    private static JsonObject Edit(string path, string oldText, string newText, bool all = false) => new()
    {
        ["path"] = path, ["old_string"] = oldText, ["new_string"] = newText, ["replace_all"] = all,
    };

    [Fact]
    public async Task Edit_replaces_a_unique_occurrence()
    {
        using var workspace = new TempWorkspace().With("a.cs", "int x = 1;\nint y = 2;\n");

        var outcome = await new EditTool(Sandbox(workspace)).InvokeAsync(Edit("a.cs", "y = 2", "y = 3"), Token);

        Assert.False(outcome.IsError);
        Assert.Equal("int x = 1;\nint y = 3;\n", Read(workspace, "a.cs"));
    }

    [Fact]
    public async Task Edit_refuses_an_ambiguous_match_unless_all_are_asked()
    {
        using var workspace = new TempWorkspace().With("a.cs", "x;\nx;\n");
        var tool = new EditTool(Sandbox(workspace));

        var refused = await tool.InvokeAsync(Edit("a.cs", "x;", "y;"), Token);
        var replaced = await tool.InvokeAsync(Edit("a.cs", "x;", "y;", all: true), Token);

        Assert.True(refused.IsError);
        Assert.Contains("2 times", refused.Content);
        Assert.False(replaced.IsError);
        Assert.Equal("y;\ny;\n", Read(workspace, "a.cs"));
    }

    [Fact]
    public async Task Edit_of_a_crlf_file_matches_lf_text_and_keeps_crlf()
    {
        using var workspace = new TempWorkspace().With("a.cs", "one\r\ntwo\r\nthree\r\n");

        var outcome = await new EditTool(Sandbox(workspace)).InvokeAsync(Edit("a.cs", "one\ntwo", "one\nTWO"), Token);

        Assert.False(outcome.IsError);
        Assert.Equal("one\r\nTWO\r\nthree\r\n", Read(workspace, "a.cs"));
    }

    [Fact]
    public async Task Edit_of_missing_text_is_an_error()
    {
        using var workspace = new TempWorkspace().With("a.cs", "x\n");

        Assert.True((await new EditTool(Sandbox(workspace)).InvokeAsync(Edit("a.cs", "nope", "y"), Token)).IsError);
    }

    [Fact]
    public async Task Write_creates_folders_and_rename_refuses_to_overwrite()
    {
        using var workspace = new TempWorkspace().With("taken.txt", "t");
        var sandbox = Sandbox(workspace);

        await new WriteTool(sandbox).InvokeAsync(new JsonObject { ["path"] = "deep/dir/new.txt", ["content"] = "n" }, Token);
        var refused = await new RenameTool(sandbox).InvokeAsync(new JsonObject { ["from"] = "deep/dir/new.txt", ["to"] = "taken.txt" }, Token);

        Assert.Equal("n", Read(workspace, "deep/dir/new.txt"));
        Assert.True(refused.IsError);
    }

    [Fact]
    public async Task Writing_into_a_hidden_folder_is_refused()
    {
        using var workspace = new TempWorkspace();

        await Assert.ThrowsAsync<ToolInputException>(() =>
            new WriteTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = ".vise/x", ["content"] = "x" }, Token));
    }

    private sealed class FakeWork(string diff) : IWorkChanges
    {
        public string Diff(string? path = null) => diff;

        public SnapshotSummary Snapshot(string message) =>
            diff.Length == 0 ? throw new InvalidOperationException("nothing changed since the last snapshot") : new(1, message, ["a.cs"]);

        public IReadOnlyDictionary<string, byte[]?> PendingChanges() => new Dictionary<string, byte[]?>();
    }

    [Fact]
    public async Task Changes_says_when_there_is_nothing_and_snapshot_reports_a_refusal_as_an_error()
    {
        var changes = await new ChangesTool(new FakeWork("")).InvokeAsync([], Token);
        var snapshot = await new SnapshotTool(new FakeWork("")).InvokeAsync(new JsonObject { ["message"] = "m" }, Token);

        Assert.Equal("no changes against the base", changes.Content);
        Assert.True(snapshot.IsError);
    }
}
