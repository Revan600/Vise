using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary><c>vise bench review</c> end to end on a scripted reviewer: a clone at the entry's base, the work in a session, the summary, the score.</summary>
[Collection(ViseHome.Collection)]
public sealed class BenchTests : IDisposable
{
    private const string File = "shop/discount.py";
    private readonly string home = Directory.CreateTempSubdirectory("vise-bench-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");
    private readonly GitRepo repo = new();

    public BenchTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        repo.Dispose();
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_bench_review_reviews_each_entry_in_its_own_workspace_and_scores_it()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write(File, Discount("> 10"));
        repo.Commit();
        var baseRevision = repo.Git("rev-parse", "HEAD").Trim();
        repo.Write(File, Discount("> 11"));
        repo.Commit();
        var work = repo.Git("rev-parse", "HEAD").Trim();
        repo.Git("checkout", "-q", baseRevision);

        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise", "bench"));
        System.IO.File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), """{"gates": []}""");
        System.IO.File.WriteAllText(Path.Combine(repo.Root, ".vise", "bench", "entries.json"), new JsonObject
        {
            ["entries"] = new JsonArray(new JsonObject
            {
                ["name"] = "bound",
                ["base"] = baseRevision,
                ["work"] = work,
                ["must"] = new JsonArray(new JsonObject { ["class"] = "b", ["what"] = "ten loses the discount", ["pattern"] = @"discount\.py:8" }),
            }),
        }.ToJsonString());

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
        Providers(reviewer.Url);

        Assert.Equal(0, await Vise(["bench", "review", "--label", "first", "--provider", "scripted-review", "--workspace", repo.Root]));

        var output = System.IO.File.ReadAllText(Path.Combine(repo.Root, ".vise", "cache", "bench", "first", "out-bound-scripted-review.txt"));
        Assert.True(output.StartsWith("REVIEW: findings  provider scripted-review, findings 1", StringComparison.Ordinal), output);
        Assert.Contains("  FINDING 1 (class b) shop/discount.py:8 - an order of eleven", output, StringComparison.Ordinal);
        Assert.Contains("REVIEW READ: review 1 on scripted-review: 1 tool call(s) (read 1)", output, StringComparison.Ordinal);
        var seen = JsonNode.Parse(reviewer.Requests[0])!["messages"]!.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        Assert.Contains("+    return 0.1 if quantity > 11 else 0.0", seen, StringComparison.Ordinal);
        Assert.Equal(baseRevision, repo.Git("rev-parse", "HEAD").Trim());
        Assert.Equal("", repo.Git("status", "--porcelain", "--", "shop"));
    }

    // Eight lines, the rule on the last one.
    private static string Discount(string bound) =>
        $"# Bulk discount: more than ten items get 10% off.\n#\n#\n#\n#\n\ndef bulk_discount(quantity):\n    return 0.1 if quantity {bound} else 0.0\n";

    private void Providers(string url)
    {
        System.IO.File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted-review", ["api"] = "openAi", ["url"] = url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        System.IO.File.WriteAllText(Path.Combine(home, "keys", "scripted-review"), "test-key");
    }

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, Token);
}
