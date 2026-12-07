using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.Core.Agent;
using Vise.Events.Runs;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>Compaction through the real command line on a scripted provider with a small window: run, then continue.</summary>
[Collection(ViseHome.Collection)]
public sealed class CompactionRunTests : IDisposable
{
    private const string Notes = "## Plan\n1. say done - in progress\n## Facts\n- brief.md:1 asks to say done\n## Cause\nnone\n## Dead ends\n- none\n"
        + "## Decisions\n- none\n## Open questions\n- none\n## Next step\nreport done";

    private readonly string home = Directory.CreateTempSubdirectory("vise-compact-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");
    private readonly GitRepo repo = new();

    public CompactionRunTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        repo.Dispose();
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_near_its_window_compacts_says_so_and_a_continue_goes_on_from_the_compacted_conversation()
    {
        // Every scripted reply counts a prompt of 1000 tokens: with a window of 1500 and 500 for the answer, the first
        // reply already reaches the start of a compaction (no room kept for growth here).
        using var server = new ScriptedModelServer(
            [ScriptedModelServer.ToolCall("c1", "read", new JsonObject { ["path"] = "brief.md" }), ScriptedModelServer.Text(Notes), ScriptedModelServer.Text("STATUS: done")]);
        Provider(server.Url);
        await Workspace();

        var (code, output) = await Captured(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "small", "--workspace", repo.Root]);

        Assert.Equal(0, code);
        Assert.Contains("COMPACTED: 1 time(s)", output, StringComparison.Ordinal);
        Assert.Contains("\"tool_choice\":\"none\"", server.Requests[1], StringComparison.Ordinal);
        Assert.Contains(Compaction.Mark, server.Requests[2], StringComparison.Ordinal);
        var sessionDir = Path.Combine(repo.Root, ".vise", "sessions", "task");
        var compacted = Assert.Single(Journals.All(Directory.GetFiles(sessionDir, "2*.jsonl").Single(f => !f.EndsWith(".transcript.jsonl", StringComparison.Ordinal))),
            e => e["type"]!.ToString() == "context_compact");
        Assert.Equal(2, compacted["step"]!.GetValue<int>());
        Assert.Contains("say done", compacted["notes"]!.ToString(), StringComparison.Ordinal);
        var log = new ConversationLog(Path.Combine(sessionDir, "conversation.jsonl"));
        Assert.StartsWith(Compaction.Mark, log.Load()[0].Content.OfType<Abstractions.Conversation.TextBlock>().Last().Text, StringComparison.Ordinal);

        using var resumed = new ScriptedModelServer([ScriptedModelServer.Text("Finished.\nSTATUS: done")]);
        Provider(resumed.Url);
        Assert.Equal(0, (await Captured(["continue", "--zone", "task", "--provider", "small", "--workspace", repo.Root])).Code);
        Assert.Contains(Compaction.Mark, resumed.Requests[0], StringComparison.Ordinal);
        Assert.Contains("Say done.", resumed.Requests[0], StringComparison.Ordinal);
        Assert.Equal(2, log.LoadTasks().Count);
    }

    private void Provider(string url)
    {
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", "small"), "test-key");
        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject
            {
                ["name"] = "small", ["api"] = "openAi", ["model"] = "scripted", ["url"] = url, ["windowTokens"] = 1500, ["maxTokens"] = 500,
            }),
        }.ToJsonString());
    }

    private async Task Workspace()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"),
            """{"gates": [], "history": {"keepTokens": 100, "compact": {"enabled": true, "reserveTokens": 0}}}""");
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"), "Say done.\n");
        Assert.Equal(0, (await Captured(["init", "--workspace", repo.Root])).Code);
        repo.Commit();
    }

    private static async Task<(int Code, string Output)> Captured(string[] args)
    {
        var before = Console.Out;
        using var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            return (await CliApplication.Create().Parse(args).InvokeAsync(null, Token), output.ToString());
        }
        finally
        {
            Console.SetOut(before);
        }
    }
}
