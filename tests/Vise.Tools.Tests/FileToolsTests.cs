using System.Text.Json.Nodes;
using Vise.Tools.Files;
using Vise.Workspace;
using Vise.TestSupport;

namespace Vise.Tools.Tests;

public class FileToolsTests
{
    private static DirectoryFiles Sandbox(TempWorkspace workspace) => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    private static string Lines(int count) => string.Join('\n', Enumerable.Range(1, count).Select(n => $"line {n}"));

    [Fact]
    public async Task Read_numbers_the_lines_of_the_asked_range()
    {
        using var workspace = new TempWorkspace().With("a.txt", Lines(10));

        var outcome = await new ReadTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = "a.txt", ["start_line"] = 3, ["end_line"] = 4 }, TestContext.Current.CancellationToken);

        Assert.False(outcome.IsError);
        Assert.Equal("a.txt (10 lines, 70 bytes)\n3\tline 3\n4\tline 4\n", outcome.Content);
    }

    [Fact]
    public async Task A_range_that_ends_before_it_starts_says_so()
    {
        using var workspace = new TempWorkspace().With("a.txt", Lines(10));

        var outcome = await new ReadTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = "a.txt", ["start_line"] = 8, ["end_line"] = 3 }, TestContext.Current.CancellationToken);

        Assert.True(outcome.IsError);
        Assert.Contains("a.txt: end_line 3 is before start_line 8", outcome.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_call_whose_tried_files_all_fail_is_an_error_and_a_new_file_is_found_by_name()
    {
        using var workspace = new TempWorkspace().With("a.txt", "a");
        var tool = new ReadTool(Sandbox(workspace));
        var missing = new JsonArray([.. Enumerable.Range(0, ReadTool.MaxTargets).Select(n => (JsonNode)new JsonObject { ["path"] = $"none{n}.txt" })]);

        var failed = await tool.InvokeAsync(new JsonObject { ["path"] = "gone.txt", ["more"] = missing }, TestContext.Current.CancellationToken);
        File.WriteAllText(Path.Combine(workspace.Root, "late.txt"), "late");
        var found = await tool.InvokeAsync(new JsonObject { ["path"] = "src/late.txt" }, TestContext.Current.CancellationToken);

        Assert.True(failed.IsError);
        Assert.StartsWith("[src/late.txt does not exist; this is late.txt]", found.Content);
    }

    [Fact]
    public async Task A_wrong_folder_reads_the_one_file_of_that_name_and_a_folder_points_to_files()
    {
        using var workspace = new TempWorkspace().With("src/deep/Prices.cs", "class Prices {}\n").With("src/Other.cs", "x\n");

        var moved = await new ReadTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = "src/Prices.cs" }, TestContext.Current.CancellationToken);
        var folder = await new ReadTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = "src/deep" }, TestContext.Current.CancellationToken);

        Assert.StartsWith("[src/Prices.cs does not exist; this is src/deep/Prices.cs]\nsrc/deep/Prices.cs (1 lines", moved.Content);
        Assert.True(folder.IsError);
        Assert.Contains("is a folder; files lists what is in it", folder.Content);
    }

    [Fact]
    public async Task Read_stops_at_its_line_limit_and_says_where_to_continue()
    {
        using var workspace = new TempWorkspace().With("big.txt", Lines(ReadTool.MaxLines + 50));

        var outcome = await new ReadTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = "big.txt" }, TestContext.Current.CancellationToken);

        Assert.Contains($"[stopped at line {ReadTool.MaxLines}; read on with start_line {ReadTool.MaxLines + 1}]", outcome.Content);
        Assert.DoesNotContain($"\nline {ReadTool.MaxLines + 1}\n", outcome.Content);
    }

    [Fact]
    public async Task A_large_file_read_without_a_range_answers_with_its_outline()
    {
        var body = string.Join('\n', Enumerable.Range(1, 400).Select(n => $"text of the section {n}"));
        using var workspace = new TempWorkspace().With("big.md", $"# Guide\n{body}\n## Rules\n{body}\n").With("big.txt", body);
        var options = new Vise.Abstractions.Tools.ReadOptions { OutlineOverChars = 1_000 };

        var outline = await new ReadTool(Sandbox(workspace), options: options).InvokeAsync(new JsonObject { ["path"] = "big.md" }, TestContext.Current.CancellationToken);
        var ranged = await new ReadTool(Sandbox(workspace), options: options).InvokeAsync(new JsonObject { ["path"] = "big.md", ["start_line"] = 2, ["end_line"] = 2 }, TestContext.Current.CancellationToken);
        var plain = await new ReadTool(Sandbox(workspace), options: options).InvokeAsync(new JsonObject { ["path"] = "big.txt" }, TestContext.Current.CancellationToken);

        Assert.StartsWith("big.md (", outline.Content);
        Assert.EndsWith("]\n1-802 (19.0 KB)  # Guide\n402-802 (9.5 KB)  ## Rules\n", outline.Content);
        Assert.Contains("read a part whole by section (read {\"path\": \"big.md\", \"section\": \"Rules\"}), other lines by start_line", outline.Content);
        Assert.EndsWith(")\n2\ttext of the section 1\n", ranged.Content);
        Assert.Contains("too big to read whole", plain.Content);
        Assert.EndsWith("1\ttext of the section 1\n41\ttext of the section 41\n81\ttext of the section 81\n121\ttext of the section 121\n161\ttext of the section 161\n"
            + "201\ttext of the section 201\n241\ttext of the section 241\n281\ttext of the section 281\n321\ttext of the section 321\n361\ttext of the section 361\n", plain.Content);
    }

    [Fact]
    public async Task Read_of_a_missing_file_is_an_error_not_an_exception()
    {
        using var workspace = new TempWorkspace();

        var outcome = await new ReadTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = "none.txt" }, TestContext.Current.CancellationToken);

        Assert.True(outcome.IsError);
    }

    [Fact]
    public async Task Grep_prints_path_line_and_text_and_honours_the_glob()
    {
        using var workspace = new TempWorkspace().With("src/a.cs", "int Total;\nvoid Other();").With("docs/a.md", "Total here");

        var outcome = await new GrepTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["pattern"] = "Total", ["glob"] = "**/*.cs" }, TestContext.Current.CancellationToken);

        Assert.Equal("src/a.cs:1: int Total;\n", outcome.Content);
    }

    [Fact]
    public async Task Grep_reports_a_bad_pattern_as_an_error()
    {
        using var workspace = new TempWorkspace();

        var outcome = await new GrepTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["pattern"] = "(" }, TestContext.Current.CancellationToken);

        Assert.True(outcome.IsError);
    }

    [Fact]
    public async Task Files_lists_matches_of_the_glob_in_order()
    {
        using var workspace = new TempWorkspace().With("src/b.cs", "").With("src/deep/a.cs", "").With("readme.md", "");

        var outcome = await new FilesTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["glob"] = "src/**/*.cs" }, TestContext.Current.CancellationToken);

        Assert.Equal("src/b.cs\nsrc/deep/a.cs", outcome.Content);
    }

    [Fact]
    public async Task Files_takes_a_folder_a_name_glob_in_any_folder_and_names_the_reference_trees()
    {
        using var workspace = new TempWorkspace().With("src/b.cs", "").With("src/deep/a.cs", "").With("src/deep/n.md", "").With("readme.md", "");
        var tool = new FilesTool(Sandbox(workspace), ["third_party/server"]);

        var folder = await tool.InvokeAsync(new JsonObject { ["path"] = "src/deep" }, TestContext.Current.CancellationToken);
        var named = await tool.InvokeAsync(new JsonObject { ["glob"] = "*.cs" }, TestContext.Current.CancellationToken);
        var relative = await tool.InvokeAsync(new JsonObject { ["glob"] = "deep/*.cs", ["path"] = "src" }, TestContext.Current.CancellationToken);
        var trees = await tool.InvokeAsync(new JsonObject { ["path"] = "third_party" }, TestContext.Current.CancellationToken);

        Assert.Equal("src/deep/a.cs\nsrc/deep/n.md", folder.Content);
        Assert.Equal("src/b.cs\nsrc/deep/a.cs\n[also readable, not listed above: read-only mounts third_party/server (files with path <mount>)]", named.Content);
        Assert.Equal("src/deep/a.cs", relative.Content);
        Assert.EndsWith("third_party/server/", trees.Content);
    }

    [Theory]
    [InlineData("src/**/*.cs", "src/a.cs", true)]
    [InlineData("src/**/*.cs", "src/x/y/a.cs", true)]
    [InlineData("src/*.cs", "src/x/a.cs", false)]
    [InlineData("**/*.md", "readme.md", true)]
    [InlineData("a?.txt", "ab.txt", true)]
    [InlineData("src/{a,b}.cs", "src/b.cs", true)]
    [InlineData("src/{a.cs", "src/{a.cs", true)]
    [InlineData("src/a}.cs", "src/a}.cs", true)]
    public void Glob_matches_folders_names_and_characters(string pattern, string path, bool matches) =>
        Assert.Equal(matches, Glob.ToRegex(pattern).IsMatch(path));

    [Fact]
    public void A_glob_of_many_stars_over_a_long_path_takes_no_time_to_fail()
    {
        var glob = Glob.ToRegex(string.Concat(Enumerable.Repeat("*a", 30)) + "b");
        var path = new string('a', 5_000);

        Assert.DoesNotMatch(glob, path);
    }

    [Fact]
    public async Task A_pattern_that_backtracks_without_end_is_an_error_not_a_hang()
    {
        using var workspace = new TempWorkspace().With("a.txt", new string('a', 40) + "!");

        var outcome = await new GrepTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["pattern"] = "^(a+)+$" }, TestContext.Current.CancellationToken);

        Assert.True(outcome.IsError);
        Assert.Contains("took too long", outcome.Content);
    }

    [Fact]
    public async Task Read_from_workspace_returns_live_file_underneath_overlay_without_marking_working_copy_shown()
    {
        using var workspace = new TempWorkspace().With("a.txt", "live-v1\n");
        var objects = new ObjectStore(Path.Combine(workspace.Root, ".vise", "objects"));
        var overlay = new OverlayFiles(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden),
            Path.Combine(workspace.Root, ".vise", "overlay"), objects);
        overlay.Write("a.txt", System.Text.Encoding.UTF8.GetBytes("overlay-edit\n"));
        File.WriteAllText(Path.Combine(workspace.Root, "a.txt"), "live-v2\n");

        var tool = new ReadTool(overlay, workspace: overlay.LiveFiles);
        var workReply = await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt" }, TestContext.Current.CancellationToken);
        var liveReply = await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt", ["from"] = "workspace" }, TestContext.Current.CancellationToken);

        Assert.False(workReply.IsError);
        Assert.Contains("overlay-edit", workReply.Content);
        Assert.Contains("a.txt", workReply.Shown);
        Assert.False(liveReply.IsError);
        Assert.Contains("a.txt [workspace]", liveReply.Content);
        Assert.Contains("live-v2", liveReply.Content);
        Assert.Empty(liveReply.Shown);
        Assert.Empty(liveReply.Lines);
    }
}
