using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.CodeIntel.Text;
using Vise.TestSupport;
using Vise.Tools.Edit;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Tools.Tests;

public sealed class EncodingTests : IDisposable
{
    private static readonly Encoding Gb18030 = CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!;
    private readonly TempWorkspace workspace = new();
    private readonly SourceText text = new(["gb18030"]);

    public void Dispose() => workspace.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DirectoryFiles Files => new(workspace.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

    private string Full(string path) => Path.Combine(workspace.Root, path);

    [Fact]
    public async Task A_file_in_a_fallback_encoding_is_read_and_edited_in_that_encoding()
    {
        File.WriteAllBytes(Full("npc.cpp"), Gb18030.GetBytes("// 怪物的血量\nint hp = 10;\n"));

        var read = await new ReadTool(Files, text).InvokeAsync(new JsonObject { ["path"] = "npc.cpp" }, Token);
        var edit = await new EditTool(Files, text).InvokeAsync(new JsonObject { ["path"] = "npc.cpp", ["old_string"] = "hp = 10;", ["new_string"] = "hp = 20; // 加倍" }, Token);

        Assert.Contains("1\t// 怪物的血量", read.Content);
        Assert.Contains("gb18030; edits keep it so", read.Content);
        Assert.False(edit.IsError, edit.Content);
        Assert.Equal("// 怪物的血量\nint hp = 20; // 加倍\n", Gb18030.GetString(File.ReadAllBytes(Full("npc.cpp"))));
    }

    [Fact]
    public async Task Grep_finds_text_in_a_fallback_encoding()
    {
        File.WriteAllBytes(Full("npc.cpp"), Gb18030.GetBytes("// 怪物的血量\n"));

        var found = await new GrepTool(Files, text).InvokeAsync(new JsonObject { ["pattern"] = "血量" }, Token);

        Assert.Contains("npc.cpp:1", found.Content);
    }

    [Fact]
    public async Task A_byte_order_mark_and_line_ends_survive_an_edit_and_a_rewrite()
    {
        File.WriteAllBytes(Full("a.cs"), [0xEF, 0xBB, 0xBF, .. "int a = 1;\r\nint b = 2;\r\n"u8]);

        await new EditTool(Files, text).InvokeAsync(new JsonObject { ["path"] = "a.cs", ["old_string"] = "a = 1;\nint b", ["new_string"] = "a = 3;\nint b" }, Token);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "int a = 3;\r\nint b = 2;\r\n"u8], File.ReadAllBytes(Full("a.cs")));

        await new WriteTool(Files, text).InvokeAsync(new JsonObject { ["path"] = "a.cs", ["content"] = "int c;\nint d;\n" }, Token);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "int c;\r\nint d;\r\n"u8], File.ReadAllBytes(Full("a.cs")));
    }

    [Fact]
    public async Task A_file_with_mixed_line_endings_keeps_every_line_as_it_was()
    {
        File.WriteAllBytes(Full("m.txt"), "a\r\nb\nc\r\n"u8.ToArray());

        await new EditTool(Files, text).InvokeAsync(new JsonObject { ["path"] = "m.txt", ["old_string"] = "b", ["new_string"] = "B" }, Token);

        Assert.Equal("a\r\nB\nc\r\n"u8.ToArray(), File.ReadAllBytes(Full("m.txt")));
    }

    [Fact]
    public async Task Text_the_file_s_encoding_cannot_hold_is_refused_and_the_file_kept()
    {
        var latin = new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n' };
        File.WriteAllBytes(Full("old.txt"), latin);

        var outcome = await new EditTool(Files, SourceText.Utf8Only).InvokeAsync(new JsonObject { ["path"] = "old.txt", ["old_string"] = "caf", ["new_string"] = "茶" }, Token);

        Assert.True(outcome.IsError);
        Assert.Contains("iso-8859-1", outcome.Content);
        Assert.Equal(latin, File.ReadAllBytes(Full("old.txt")));
    }

    [Fact]
    public async Task An_outline_of_a_big_file_shows_no_text_of_it_and_a_range_does()
    {
        workspace.With("big.py", string.Concat(Enumerable.Range(1, 40).Select(n => $"def f{n}():\n    return {n}\n")));
        var tool = new ReadTool(Files, options: new ReadOptions { OutlineOverChars = 100 });

        var outline = await tool.InvokeAsync(new JsonObject { ["path"] = "big.py" }, Token);
        var range = await tool.InvokeAsync(new JsonObject { ["path"] = "big.py", ["start_line"] = 1, ["end_line"] = 4 }, Token);

        Assert.Contains("too big to read whole", outline.Content);
        Assert.Empty(outline.Shown);
        Assert.Equal(["big.py"], range.Shown);
    }

    [Fact]
    public async Task A_read_says_its_answer_is_only_lines_when_nothing_else_is_in_it()
    {
        workspace.With("a.txt", "a1\na2\na3\n").With("sub/b.txt", "b1\n");
        var tool = new ReadTool(Files);
        Task<ToolOutcome> Read(JsonObject input) => tool.InvokeAsync(input, Token);

        var plain = await Read(new JsonObject { ["path"] = "a.txt", ["start_line"] = 2 });
        var withMissing = await Read(new JsonObject { ["path"] = "a.txt", ["more"] = new JsonArray(new JsonObject { ["path"] = "missing.txt" }) });
        var otherFolder = await Read(new JsonObject { ["path"] = "b.txt" });

        Assert.True(plain.LinesOnly);
        Assert.Equal(["a2", "a3"], Assert.Single(plain.Lines).Lines);
        Assert.False(withMissing.LinesOnly);
        Assert.Contains("[b.txt does not exist; this is sub/b.txt]", otherFolder.Content);
        Assert.False(otherFolder.LinesOnly);
    }

    [Fact]
    public async Task Read_takes_several_files_in_one_call_and_says_which_were_left_out()
    {
        workspace.With("a.txt", "a1\na2\na3\n").With("b.txt", "b1\nb2\n");

        var outcome = await new ReadTool(Files).InvokeAsync(new JsonObject
        {
            ["path"] = "a.txt", ["start_line"] = 2, ["end_line"] = 3,
            ["more"] = new JsonArray(new JsonObject { ["path"] = "missing.txt" }, new JsonObject { ["path"] = "b.txt" }),
        }, Token);
        var many = await new ReadTool(Files).InvokeAsync(new JsonObject
        {
            ["path"] = "a.txt",
            ["more"] = new JsonArray([.. Enumerable.Range(0, ReadTool.MaxTargets).Select(_ => (JsonNode)new JsonObject { ["path"] = "b.txt", ["start_line"] = 1, ["end_line"] = 1 })]),
        }, Token);

        Assert.False(outcome.IsError);
        Assert.Equal("a.txt (3 lines, 9 bytes)\n2\ta2\n3\ta3\n\nno file missing.txt\n\nb.txt (2 lines, 6 bytes)\n1\tb1\n2\tb2\n", outcome.Content);
        Assert.Equal(["a.txt", "b.txt"], outcome.Shown);
        Assert.Equal(["a.txt", "b.txt"], many.Shown.Distinct());
        Assert.EndsWith("[not done in this call (at most 8 files and one answer's size): b.txt:1-1; ask for them in another call]\n", many.Content);
    }
}
