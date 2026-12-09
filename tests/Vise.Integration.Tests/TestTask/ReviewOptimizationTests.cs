using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>End-to-end checks for multi-round review session continuation and round 2+ delta preloading.</summary>
[Collection(ViseHome.Collection)]
public sealed class ReviewOptimizationTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-review-opt-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");
    private readonly GitRepo repo = new();

    public ReviewOptimizationTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        repo.Dispose();
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Review_continue_session_resumes_with_delta_and_preloads_only_on_follow_up(bool continueSession)
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write("shop/discount.py", """
            def bulk_discount(quantity: int) -> float:
                if quantity > 10:
                    return 0.1
                return 0.0
            """);
        repo.Write("shop/order.py", """
            def order_total(quantity: int) -> float:
                return quantity * 10.0
            """);
        repo.Write("brief.md", "SECRET_BRIEF_MARKER: apply bulk discount.\n");
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), new JsonObject
        {
            ["gates"] = new JsonArray("review"),
            ["review"] = new JsonObject
            {
                ["provider"] = "scripted-review",
                ["rounds"] = 3,
                ["pack"] = false,
                ["continueSession"] = continueSession,
                ["deltaPreloadChars"] = 20_000,
            },
        }.ToJsonString());
        repo.Commit();

        using var author = new ScriptedModelServer(
        [
            // Round 1 work: edits shop/discount.py only
            ScriptedModelServer.ToolCall("e1", "edit", new JsonObject
            {
                ["path"] = "shop/discount.py",
                ["old_string"] = "if quantity > 10:",
                ["new_string"] = "if quantity >= 10:",
            }),
            ScriptedModelServer.Text("STATUS: done"),
            // Round 2 work: edits shop/order.py only (discount.py untouched since round 1)
            ScriptedModelServer.ToolCall("e2", "edit", new JsonObject
            {
                ["path"] = "shop/order.py",
                ["old_string"] = "return quantity * 10.0",
                ["new_string"] = "return quantity * 10.0 * (1.0 - (0.1 if quantity >= 10 else 0.0))",
            }),
            ScriptedModelServer.Text("STATUS: done"),
        ]);

        // Round 1 has no preload, so reviewer opens shop/discount.py explicitly.
        // Round 2 with continueSession gets delta preload of shop/order.py (seeds mustOpen), so it can reply directly;
        // without continueSession, reviewer opens both files in round 2.
        List<JsonObject> reviewerReplies = continueSession
            ?
            [
                ScriptedModelServer.ToolCall("r1", "read", new JsonObject { ["path"] = "shop/discount.py" }),
                ScriptedModelServer.Text(Round1Finding),
                ScriptedModelServer.Text(Round2Green),
            ]
            :
            [
                ScriptedModelServer.ToolCall("r1", "read", new JsonObject { ["path"] = "shop/discount.py" }),
                ScriptedModelServer.Text(Round1Finding),
                ScriptedModelServer.ToolCall("r2", "read", new JsonObject { ["path"] = "shop/discount.py" }),
                ScriptedModelServer.ToolCall("r3", "read", new JsonObject { ["path"] = "shop/order.py" }),
                ScriptedModelServer.Text(Round2Green),
            ];
        using var reviewer = new ScriptedModelServer(reviewerReplies);
        WriteProviders(("author", author.Url), ("scripted-review", reviewer.Url));

        Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "author", "--workspace", repo.Root]));

        // Round 1 never preloads (even when continueSession is true) and never leaks the hidden brief.
        var round1User = JsonNode.Parse(reviewer.Requests[0])!["messages"]![1]!["content"]!.GetValue<string>();
        Assert.DoesNotContain("# Read for you before your first step", round1User, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_BRIEF_MARKER", round1User, StringComparison.Ordinal);

        var round2Messages = JsonNode.Parse(reviewer.Requests[2])!["messages"]!.AsArray();
        var round2LastUser = round2Messages[^1]!.ToJsonString(Relaxed);
        var conversationFile = Path.Combine(repo.Root, ".vise", "sessions", "task", "review", "conversation.jsonl");

        if (continueSession)
        {
            Assert.Equal(3, reviewer.Requests.Count);
            Assert.True(File.Exists(conversationFile));
            // system + round1 user + round1 tool-call assistant + round1 tool result + round1 final assistant + round2 user
            Assert.Equal(6, round2Messages.Count);
            Assert.Contains("# Round 2: delta since your previous review", round2LastUser, StringComparison.Ordinal);
            Assert.Contains("# Read for you before your first step", round2LastUser, StringComparison.Ordinal);
            Assert.Contains("def order_total(quantity: int) -> float:", round2LastUser, StringComparison.Ordinal);
            Assert.DoesNotContain("def bulk_discount", round2LastUser, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_BRIEF_MARKER", round2LastUser, StringComparison.Ordinal);

            var round2Dir = Path.Combine(repo.Root, ".vise", "sessions", "task", "review", "round-2");
            var journal = Directory.GetFiles(round2Dir, "*.jsonl").Single(f => !f.EndsWith(".transcript.jsonl", StringComparison.Ordinal));
            Assert.Contains("preloaded", File.ReadAllText(journal), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(5, reviewer.Requests.Count);
            Assert.False(File.Exists(conversationFile));
            // Fresh session: system + round2 user only, carrying full diff including shop/discount.py, no preload.
            Assert.Equal(2, round2Messages.Count);
            Assert.Contains("# The work", round2LastUser, StringComparison.Ordinal);
            Assert.DoesNotContain("# Read for you before your first step", round2LastUser, StringComparison.Ordinal);
            Assert.Contains("shop/discount.py", round2LastUser, StringComparison.Ordinal);
            Assert.Contains("shop/order.py", round2LastUser, StringComparison.Ordinal);
        }
    }

    private const string Round1Finding = """
        REVIEW: findings

        FINDING 1
        CLASS: d
        WHERE: shop/order.py:2
        WHAT: order_total ignores the bulk discount.
        SCENARIO: quantity 10 -> order_total returns 100.0 instead of 90.0
        EVIDENCE: shop/order.py:2 - multiplies quantity by 10.0 without applying discount
        VERDICT: CONFIRMED

        SCENARIOS:
        S1: quantity 10 order | base: 100.0 | work: 100.0 | WRONG - FINDING 1
        """;

    private const string Round2Green = """
        REVIEW: green

        RULING 1: FIXED - shop/order.py:2 now applies the 10% discount for quantity >= 10

        SCENARIOS:
        S1: quantity 10 order | base: 100.0 | work: 90.0 | right (shop/order.py:2)
        """;

    private void WriteProviders(params (string Name, string Url)[] entries)
    {
        var list = new JsonArray();
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        foreach (var (name, url) in entries)
        {
            list.Add(new JsonObject { ["name"] = name, ["api"] = "openAi", ["url"] = url, ["model"] = "scripted" });
            File.WriteAllText(Path.Combine(home, "keys", name), "test-key");
        }

        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject { ["providers"] = list }.ToJsonString());
    }

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, Token);
}
