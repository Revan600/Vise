using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary><c>vise review --work</c> on a scripted reviewer: a clone at the base, the branch's work in a session there, one blind review.</summary>
[Collection(ViseHome.Collection)]
public sealed class BranchReviewTests : IDisposable
{
    private const string File = "shop/discount.py";
    private readonly string home = Directory.CreateTempSubdirectory("vise-review-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");
    private readonly GitRepo repo = new();

    public BranchReviewTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        repo.Dispose();
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_pushed_branch_is_reviewed_in_a_workspace_of_its_own()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write(File, Discount("> 10"));
        repo.Commit();
        var baseRevision = repo.Git("rev-parse", "HEAD").Trim();
        repo.Write(File, Discount("> 11"));
        repo.Commit();
        repo.Git("branch", "pushed", "HEAD");
        repo.Git("checkout", "-q", baseRevision);
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        System.IO.File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), """{"gates": [], "trees": {"ref": "refsrc"}, "prompts": {"includeRoots": ["docs"]}}""");
        Directory.CreateDirectory(Path.Combine(repo.Root, "refsrc"));
        System.IO.File.WriteAllText(Path.Combine(repo.Root, "refsrc", "lib.c"), "int f(void);");
        using var reviewer = new ScriptedModelServer(
        [
            ScriptedModelServer.ToolCall("r1", "read", new JsonObject { ["path"] = File }),
            ScriptedModelServer.Text("""
                REVIEW: findings

                FINDING 1
                CLASS: b
                WHERE: shop/discount.py:8
                WHAT: an order of eleven no longer gets the bulk rate.
                SCENARIO: quantity 11 -> bulk_discount returns 0.0
                EVIDENCE: shop/discount.py:8 - compares with > 11; shop/discount.py:1 - the rule says more than ten
                VERDICT: CONFIRMED

                SCENARIOS:
                S1: an order of 11 | base: the bulk rate | work: full price | WRONG - FINDING 1

                PACK:
                P1: FINDING 1
                """),
        ]);
        System.IO.File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted-review", ["api"] = "openAi", ["url"] = reviewer.Url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        System.IO.File.WriteAllText(Path.Combine(home, "keys", "scripted-review"), "test-key");

        Assert.Equal(1, await Vise(["review", "--zone", "pushed", "--provider", "scripted-review", "--work", "pushed", "--base", baseRevision, "--workspace", repo.Root]));

        var clone = Path.Combine(repo.Root, ".vise", "cache", "reviews", "pushed");
        Assert.True(Directory.Exists(Path.Combine(clone, ".git")));
        var cloneConfig = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(clone, ".vise", "vise.json")))!;
        Assert.Equal(Path.Combine(repo.Root, "refsrc"), cloneConfig["trees"]!["ref"]!.GetValue<string>());
        Assert.Equal(Path.Combine(repo.Root, "docs"), cloneConfig["prompts"]!["includeRoots"]![0]!.GetValue<string>());
        Assert.All(Directory.GetFiles(Path.Combine(clone, ".vise", "sessions", "pushed", "review"), "*.jsonl"),
            journal => Assert.Contains("runner_end", System.IO.File.ReadLines(journal).Last(), StringComparison.Ordinal));
        Assert.Equal(2, reviewer.Requests.Count);
        var seen = JsonNode.Parse(reviewer.Requests[0])!["messages"]!.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Assert.Contains("+    return 0.1 if quantity > 11 else 0.0", seen, StringComparison.Ordinal);
        Assert.Equal(baseRevision, repo.Git("rev-parse", "HEAD").Trim());
        Assert.Equal("", repo.Git("status", "--porcelain", "--", "shop"));
    }

    [Fact]
    public async Task A_reviewer_out_of_form_after_its_retries_gives_no_review_and_its_journal_says_so()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write(File, Discount("> 10"));
        repo.Commit();
        var baseRevision = repo.Git("rev-parse", "HEAD").Trim();
        repo.Write(File, Discount("> 11"));
        repo.Commit();
        repo.Git("branch", "pushed", "HEAD");
        repo.Git("checkout", "-q", baseRevision);
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        System.IO.File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), """{"gates": [], "review": {"pack": false}}""");
        using var reviewer = new ScriptedModelServer([.. Enumerable.Repeat(ScriptedModelServer.Text("Looks fine to me."), 6)]);
        System.IO.File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted-review", ["api"] = "openAi", ["url"] = reviewer.Url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        System.IO.File.WriteAllText(Path.Combine(home, "keys", "scripted-review"), "test-key");

        var exit = await Vise(["review", "--zone", "pushed", "--provider", "scripted-review", "--work", "pushed", "--base", baseRevision, "--workspace", repo.Root]);

        Assert.Equal(3, exit);
        var round = Directory.GetFiles(Path.Combine(repo.Root, ".vise", "cache", "reviews", "pushed", ".vise", "sessions", "pushed", "review", "round-1"), "*.jsonl")
            .Single(f => !f.EndsWith(".transcript.jsonl", StringComparison.Ordinal));
        var end = JsonNode.Parse(System.IO.File.ReadLines(round).Last())!;
        Assert.Equal("runner_end", end["type"]!.ToString());
        Assert.Equal("unusable", end["status"]!.ToString());
        Assert.Contains(System.IO.File.ReadLines(round), l => l.Contains("\"type\":\"gate\"", StringComparison.Ordinal) && l.Contains("\"passed\":false", StringComparison.Ordinal));
    }

    // Eight lines, the rule on the last one.
    private static string Discount(string bound) =>
        $"# Bulk discount: more than ten items get 10% off.\n#\n#\n#\n#\n\ndef bulk_discount(quantity):\n    return 0.1 if quantity {bound} else 0.0\n";

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, Token);
}
