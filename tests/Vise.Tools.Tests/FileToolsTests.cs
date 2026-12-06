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
        Assert.Equal("3\tline 3\n4\tline 4\n", outcome.Content);
    }

    [Fact]
    public async Task Read_stops_at_its_line_limit_and_says_where_to_continue()
    {
        using var workspace = new TempWorkspace().With("big.txt", Lines(ReadTool.MaxLines + 50));

        var outcome = await new ReadTool(Sandbox(workspace)).InvokeAsync(new JsonObject { ["path"] = "big.txt" }, TestContext.Current.CancellationToken);

        Assert.Contains($"continue with start_line {ReadTool.MaxLines + 1}", outcome.Content);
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

        Assert.StartsWith("[big.md: ", outline.Content);
        Assert.EndsWith("]\n1\t# Guide\n402\t## Rules\n", outline.Content);
        Assert.Equal("2\ttext of the section 1\n", ranged.Content);
        Assert.StartsWith("1\ttext of the section 1\n", plain.Content);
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

    [Theory]
    [InlineData("src/**/*.cs", "src/a.cs", true)]
    [InlineData("src/**/*.cs", "src/x/y/a.cs", true)]
    [InlineData("src/*.cs", "src/x/a.cs", false)]
    [InlineData("**/*.md", "readme.md", true)]
    [InlineData("a?.txt", "ab.txt", true)]
    public void Glob_matches_folders_names_and_characters(string pattern, string path, bool matches) =>
        Assert.Equal(matches, Glob.ToRegex(pattern).IsMatch(path));
}
