using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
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
    public async Task Edit_answers_with_the_changed_lines_numbered_as_read_numbers_them()
    {
        using var workspace = new TempWorkspace().With("a.cs", string.Concat(Enumerable.Range(1, 10).Select(n => $"line {n}\n")));

        var outcome = await new EditTool(Sandbox(workspace)).InvokeAsync(Edit("a.cs", "line 5\n", "line 5\nadded\n"), Token);

        Assert.StartsWith("edited a.cs (1 replacement; file now 11 lines,", outcome.Content);
        Assert.EndsWith("lines 2-9 now:\n2\tline 2\n3\tline 3\n4\tline 4\n5\tline 5\n6\tadded\n7\tline 6\n8\tline 7\n9\tline 8", outcome.Content);
    }

    [Fact]
    public async Task A_missed_old_text_says_where_it_parts_from_the_file()
    {
        using var workspace = new TempWorkspace().With("a.cs", "void Pay()\n{\n    Charge(total);\n    Log();\n}\n");

        var outcome = await new EditTool(Sandbox(workspace)).InvokeAsync(Edit("a.cs", "void Pay()\n{\n    Charge(sum);\n", "x"), Token);

        Assert.True(outcome.IsError);
        Assert.Contains("its first 2 line(s) match the file at line 1, then your line 3 reads `    Charge(sum);` while the file has, from line 3:\n3\t    Charge(total);", outcome.Content);
    }

    [Fact]
    public async Task More_edits_in_one_call_are_each_answered_and_a_failed_one_stops_none()
    {
        using var workspace = new TempWorkspace().With("a.cs", "alpha\nbeta\n").With("b.cs", "gamma\n");
        var input = Edit("a.cs", "alpha", "ALPHA");
        input["more"] = new JsonArray(
            new JsonObject { ["old_string"] = "missing", ["new_string"] = "x" },
            new JsonObject { ["path"] = "b.cs", ["old_string"] = "gamma", ["new_string"] = "GAMMA" });

        var outcome = await new EditTool(Sandbox(workspace)).InvokeAsync(input, Token);

        Assert.False(outcome.IsError);
        Assert.StartsWith("2 of 3 edits applied; not applied: [2] - they changed nothing, send only those again", outcome.Content);
        Assert.Equal("ALPHA\nbeta\n", Read(workspace, "a.cs"));
        Assert.Equal("GAMMA\n", Read(workspace, "b.cs"));
    }

    [Fact]
    public async Task An_edit_without_a_path_names_the_file_that_holds_its_text_and_siblings_with_it_are_named()
    {
        using var workspace = new TempWorkspace()
            .With("src/a.cs", "var total = price * count;\n").With("src/b.cs", "var total = price * count;\n").With("lib/c.cs", "other\n");
        var tool = new EditTool(Sandbox(workspace));

        var noPath = await tool.InvokeAsync(new JsonObject { ["old_string"] = "var total = price * count;", ["new_string"] = "x" }, Token);
        var done = await tool.InvokeAsync(Edit("src/a.cs", "var total = price * count;", "var total = Price(count);"), Token);

        Assert.True(noPath.IsError);
        Assert.Contains("old_string occurs in: src/a.cs, src/b.cs", noPath.Content);
        Assert.Contains("The same old text is also in 1 other file(s) of src: b.cs. If they need the same change, replace_in_files with glob src/*.cs", done.Content);
    }

    [Fact]
    public async Task For_a_file_of_the_root_the_suggested_glob_takes_the_root_only_and_new_string_is_required()
    {
        using var workspace = new TempWorkspace().With("a.cs", "var total = price * count;\n").With("b.cs", "var total = price * count;\n");
        var tool = new EditTool(Sandbox(workspace));

        var missing = await tool.InvokeAsync(new JsonObject { ["path"] = "a.cs", ["old_string"] = "var total = price * count;" }, Token);
        var done = await tool.InvokeAsync(Edit("a.cs", "var total = price * count;", "var total = Price(count);"), Token);

        Assert.True(missing.IsError);
        Assert.Equal("var total = price * count;\n", Read(workspace, "a.cs").Replace("Price(count)", "price * count", StringComparison.Ordinal));
        Assert.Contains("replace_in_files with glob ./*.cs", done.Content);
        Assert.True(Vise.Tools.Files.Glob.Matcher("./*.cs")("b.cs"));
        Assert.False(Vise.Tools.Files.Glob.Matcher("./*.cs")("src/b.cs"));
    }

    [Fact]
    public async Task Write_refuses_to_shrink_a_base_file_to_less_than_half_without_overwrite_and_checks_yaml()
    {
        using var workspace = new TempWorkspace().With("big.cs", string.Concat(Enumerable.Range(1, 100).Select(n => $"line {n}\n")));
        var tool = new WriteTool(Sandbox(workspace), inBase: path => path == "big.cs");

        var refused = await tool.InvokeAsync(new JsonObject { ["path"] = "big.cs", ["content"] = "placeholder\n" }, Token);
        var forced = await tool.InvokeAsync(new JsonObject { ["path"] = "big.cs", ["content"] = "placeholder\n", ["overwrite"] = true }, Token);
        var yaml = await tool.InvokeAsync(new JsonObject { ["path"] = "c.yaml", ["content"] = "a: [1\n" }, Token);
        var noContent = await tool.InvokeAsync(new JsonObject { ["path"] = "d.txt" }, Token);

        Assert.True(refused.IsError);
        Assert.Contains("replace all 100 lines of big.cs with 1 line(s)", refused.Content);
        Assert.False(forced.IsError);
        Assert.Equal("placeholder\n", Read(workspace, "big.cs"));
        Assert.Contains("YAML ERROR at line", yaml.Content);
        Assert.True(noContent.IsError);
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
    public async Task A_rename_that_changes_only_the_case_renames()
    {
        using var workspace = new TempWorkspace().With("pricing.cs", "class Pricing {}\n");

        var renamed = await new RenameTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["from"] = "pricing.cs", ["to"] = "Pricing.cs" }, Token);

        Assert.False(renamed.IsError, renamed.Content);
        Assert.Equal(["Pricing.cs"], Directory.GetFiles(workspace.Root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Writing_into_a_hidden_folder_is_refused()
    {
        using var workspace = new TempWorkspace();

        await Assert.ThrowsAsync<ToolInputException>(() =>
            new WriteTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = ".vise/x", ["content"] = "x" }, Token));
    }

    [Fact]
    public async Task Changes_says_when_there_is_nothing_and_snapshot_reports_a_refusal_as_an_error()
    {
        var changes = await new ChangesTool(new FakeWorkChanges()).InvokeAsync([], Token);
        var snapshot = await new SnapshotTool(new FakeWorkChanges()).InvokeAsync(new JsonObject { ["message"] = "m" }, Token);

        Assert.Equal("no changes against the base", changes.Content);
        Assert.True(snapshot.IsError);
    }
}
