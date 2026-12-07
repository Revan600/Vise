using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Config.Project;
using Vise.TestSupport;
using Vise.Testing.Gates;

namespace Vise.Testing.Tests;

public sealed class FlipNoticeToolTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string Base = "Assert.True(hungryShare > 0.5);\nAssert.True(a);\n";

    private readonly FakeWorkChanges work = new();
    private readonly AssertionChanges assertions;

    public FlipNoticeToolTests() => assertions = new AssertionChanges(work, new TestConfig { Command = "x", Files = ["tests/**"] });

    // Writes the given test file text into the work, as an edit would; or fails and changes nothing.
    private sealed class Writer(FakeWorkChanges work, string path, string text, bool fails = false) : ITool
    {
        public ToolSchema Schema { get; } = new("edit", "edit", new JsonObject());

        public ToolAccess Access => ToolAccess.Write;

        public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
        {
            if (fails)
            {
                return Task.FromResult(ToolOutcome.Error("old_string not found"));
            }

            work.Change(path, Base, text);
            return Task.FromResult(ToolOutcome.Ok("edited") with { LinesOnly = true });
        }
    }

    private Task<ToolOutcome> Edit(string text, string path = "tests/ShareTests.cs", bool fails = false) =>
        new FlipNoticeTool(new Writer(work, path, text, fails), assertions).InvokeAsync(new JsonObject(), Token);

    [Fact]
    public async Task An_edit_that_inverts_an_assertion_says_so_once()
    {
        var first = await Edit("Assert.True(hungryShare < 0.5);\nAssert.True(a);\n");
        var again = await Edit("Assert.True(hungryShare < 0.5);\nAssert.True(a);\nAssert.True(b);\n");

        Assert.StartsWith("edited", first.Content, StringComparison.Ordinal);
        Assert.Contains("NOTE: this change inverts 1 assertion(s)", first.Content);
        Assert.Contains("tests/ShareTests.cs: FLIPPED (> -> <) `Assert.True(hungryShare > 0.5);` -> `Assert.True(hungryShare < 0.5);`", first.Content);
        Assert.Contains(TestChangesGate.Section, first.Content);
        Assert.False(first.LinesOnly);
        Assert.Equal("edited", again.Content);
    }

    [Fact]
    public async Task An_edit_that_keeps_the_expectations_or_fails_says_nothing()
    {
        var kept = await Edit("Assert.True(hungryShare > 0.5);\nAssert.True(a);\nAssert.True(b);\n");
        var failed = await Edit("Assert.False(a);\n", fails: true);
        var notATest = await Edit("Assert.True(hungryShare < 0.5);\n", path: "src/Share.cs");

        Assert.Equal("edited", kept.Content);
        Assert.True(kept.LinesOnly);
        Assert.Equal("old_string not found", failed.Content);
        Assert.Equal("edited", notATest.Content);
    }

    [Fact]
    public async Task An_inversion_told_at_the_edit_and_explained_passes_the_gate_at_once()
    {
        await Edit("Assert.True(hungryShare < 0.5);\nAssert.True(a);\n");
        var gate = new TestChangesGate(assertions);

        var unexplained = await gate.CheckAsync("STATUS: done", Token);
        var explained = await gate.CheckAsync("STATUS: done\nTESTS CHANGED: tests/ShareTests.cs - the brief says a hungry pet waits", Token);

        Assert.False(unexplained.Passed);
        Assert.Contains("tests/ShareTests.cs: Assert.True(hungryShare > 0.5);", unexplained.Feedback);
        Assert.True(explained.Passed);
    }

    [Fact]
    public async Task An_inversion_made_after_the_last_edit_notice_is_still_sent_back_once()
    {
        await Edit("Assert.True(hungryShare < 0.5);\nAssert.True(a);\n");
        work.Change("tests/ShareTests.cs", Base, "Assert.True(hungryShare < 0.5);\nAssert.False(a);\n");
        var gate = new TestChangesGate(assertions);
        const string Report = "STATUS: done\nTESTS CHANGED: tests/ShareTests.cs - the brief says so";

        var first = await gate.CheckAsync(Report, Token);
        var second = await gate.CheckAsync(Report, Token);

        Assert.False(first.Passed);
        Assert.Contains("Assert.False(a);", first.Feedback);
        Assert.True(second.Passed);
    }
}
