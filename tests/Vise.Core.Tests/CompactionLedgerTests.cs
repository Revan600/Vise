using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public sealed class CompactionLedgerTests
{
    private static CallKind Kind(string name) => name switch
    {
        "read" => CallKind.Read,
        "edit" or "rename" or "replace_in_files" or "snapshot" => CallKind.Change,
        "run_tests" => CallKind.Test,
        _ => CallKind.Other,
    };

    private static List<ChatMessage> Step(string name, string input, string result, bool error = false)
    {
        var id = Guid.NewGuid().ToString("N");
        return
        [
            new ChatMessage(ChatRole.Assistant, [new ToolUseBlock(id, name, JsonNode.Parse(input)!.AsObject())]),
            new ChatMessage(ChatRole.User, [new ToolResultBlock(id, result, error)]),
        ];
    }

    private static string Block(params List<ChatMessage>[] steps)
    {
        var ledger = new CompactionLedger(Kind);
        ledger.Add(ChatMessage.UserText("task"));
        ledger.AddRange(steps.SelectMany(s => s));
        return ledger.Block();
    }

    private static string Line(string block, string start) => block.Split('\n').Single(l => l.StartsWith(start, StringComparison.Ordinal));

    [Fact]
    public void Changes_are_counted_by_path_with_parts_renames_and_globs_and_a_failed_change_is_not()
    {
        var block = Block(
            Step("edit", """{"path":"src\\a.cs","old_string":"x","new_string":"y","more":[{"path":"./src/b.cs","old_string":"x","new_string":"y"}]}""", "edited"),
            Step("edit", """{"path":"src/a.cs","old_string":"x","new_string":"y"}""", "edited"),
            Step("edit", """{"path":"src/c.cs","old_string":"x","new_string":"y"}""", "old text not found", error: true),
            Step("rename", """{"from":"d.cs","to":"e.cs"}""", "renamed"),
            Step("replace_in_files", """{"glob":"*.cs","path":"src","old_string":"x","new_string":"y"}""", "replaced"),
            Step("grep", """{"pattern":"x","path":"src/f.cs"}""", "matches"));

        Assert.Equal("files changed (5): d.cs, e.cs, glob *.cs under src, src/a.cs (2x), src/b.cs", Line(block, "files changed"));
        Assert.DoesNotContain("other changes", block, StringComparison.Ordinal);
        Assert.StartsWith("STATE (computed by the harness from your calls) after step 6", block, StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_that_names_no_path_is_listed_by_its_result()
    {
        var block = Block(Step("snapshot", """{"message":"first cut"}""", "snapshot 1: src/a.cs\nmore"));

        Assert.Contains("other changes (1):\n  step 1 snapshot: snapshot 1: src/a.cs\n", block, StringComparison.Ordinal);
        Assert.Equal("files changed (0): none", Line(block, "files changed"));
    }

    [Fact]
    public void Test_runs_keep_the_verdict_and_failure_names_but_not_their_messages()
    {
        var block = Block(Step("run_tests", """{"tests":["CartTests"]}""",
            "RESULT: fail - 1 of 3 failed\n[FAIL] Shop.CartTests.Total: expected 3 but was 4\n[PROBLEM] the build warned\n--- what the passing tests wrote"));

        Assert.Contains("test runs (1):\n  step 1: {\"tests\":[\"CartTests\"]} -> RESULT: fail - 1 of 3 failed\n    [FAIL] Shop.CartTests.Total\n    [PROBLEM] the build warned\n",
            block, StringComparison.Ordinal);
        Assert.DoesNotContain("expected 3", block, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_last_twelve_test_runs_are_shown()
    {
        var block = Block([.. Enumerable.Range(1, 13).Select(i => Step("run_tests", $$"""{"tests":["T{{i}}"]}""", "RESULT: pass - 1 test(s) passed"))]);

        Assert.Contains("test runs (13, last 12):", block, StringComparison.Ordinal);
        Assert.DoesNotContain("T1\"", block, StringComparison.Ordinal);
        Assert.Contains("T13", block, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_merge_touching_ranges_per_file_and_keep_symbols_sections_and_outlines()
    {
        var block = Block(
            Step("read", """{"path":"a.cs","start_line":1,"end_line":100}""", "text"),
            Step("read", """{"path":"a.cs","start_line":101,"end_line":150,"more":[{"path":"a.cs","start_line":300},{"path":"b.md","section":"Numbers"}]}""", "text"),
            Step("read", """{"path":"c.cs"}""", "text"),
            Step("read", """{"path":"d.cs","outline":true,"more":[{"symbol":"Cart.Total"}]}""", "text"),
            Step("read", """{"path":"e.cs","start_line":5,"end_line":9}""", "no such file", error: true));

        Assert.Equal("files read (4): a.cs 1-150,300-end, b.md section \"Numbers\", c.cs whole, d.cs outline,symbol Cart.Total", Line(block, "files read"));
    }

    [Fact]
    public void A_file_read_whole_and_in_parts_is_whole_and_an_open_end_takes_the_ranges_after_it()
    {
        var block = Block(
            Step("read", """{"path":"a.cs"}""", "text"),
            Step("read", """{"path":"a.cs","start_line":10,"end_line":20}""", "text"),
            Step("read", """{"path":"b.cs","start_line":100}""", "text"),
            Step("read", """{"path":"b.cs","start_line":150,"end_line":160}""", "text"));

        Assert.Equal("files read (2): a.cs whole, b.cs 100-end", Line(block, "files read"));
    }

    [Fact]
    public void An_empty_run_says_none_everywhere()
    {
        var block = Block();

        Assert.Equal("STATE (computed by the harness from your calls) after step 0\nfiles changed (0): none\ntest runs (0): none\nfiles read (0): none", block);
    }
}
