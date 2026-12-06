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
        var (baseRevision, work) = BaseAndWork();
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

        using var reviewer = Reviewer();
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

    [Fact]
    public async Task A_pushed_branch_is_reviewed_in_a_workspace_of_its_own()
    {
        var (baseRevision, work) = BaseAndWork();
        repo.Git("branch", "pushed", work);
        using var reviewer = Reviewer();
        Providers(reviewer.Url);

        Assert.Equal(1, await Vise(["review", "--zone", "pushed", "--provider", "scripted-review", "--work", "pushed", "--base", baseRevision, "--workspace", repo.Root]));

        Assert.True(Directory.Exists(Path.Combine(repo.Root, ".vise", "cache", "reviews", "pushed", ".git")));
        Assert.Equal(baseRevision, repo.Git("rev-parse", "HEAD").Trim());
        Assert.Equal(2, reviewer.Requests.Count);
    }

    // The base with the rule, the work that moves its bound; the workspace is left at the base.
    private (string Base, string Work) BaseAndWork()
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
        return (baseRevision, work);
    }

    private static ScriptedModelServer Reviewer() => new(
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

    [Fact]
    public async Task An_ab_runs_every_task_on_every_arm_and_packs_the_runs_blind()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write(File, Discount("> 10"));
        repo.Commit();
        var baseRevision = repo.Git("rev-parse", "HEAD").Trim();
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise", "bench"));
        System.IO.File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), """{"gates": ["do-not-touch"], "review": {"rounds": 3}}""");
        System.IO.File.WriteAllText(Path.Combine(repo.Root, ".vise", "bench", "brief.md"), "Ten items get the discount too.\n");
        System.IO.File.WriteAllText(Path.Combine(repo.Root, ".vise", "bench", "ab.json"), new JsonObject
        {
            ["tasks"] = new JsonArray(new JsonObject { ["name"] = "bound", ["base"] = baseRevision, ["brief"] = "brief.md" }),
            ["arms"] = new JsonArray(
                new JsonObject { ["name"] = "quick", ["provider"] = "quick" },
                new JsonObject { ["name"] = "careful", ["provider"] = "careful", ["config"] = new JsonObject { ["gates"] = new JsonArray() } }),
            ["repeats"] = 1,
        }.ToJsonString());

        JsonObject Fix(string id) => ScriptedModelServer.ToolCall(id, "edit", new JsonObject { ["path"] = File, ["old_string"] = "> 10", ["new_string"] = ">= 10" });
        using var quick = new ScriptedModelServer([Fix("q1"), ScriptedModelServer.Text("STATUS: done")]);
        using var careful = new ScriptedModelServer(
            [ScriptedModelServer.ToolCall("c0", "read", new JsonObject { ["path"] = File }), Fix("c1"), ScriptedModelServer.Text("STATUS: done")]);
        Providers(("quick", quick.Url), ("careful", careful.Url));

        Assert.Equal(0, await Vise(["bench", "ab", "--plan", Path.Combine(repo.Root, ".vise", "bench", "ab.json"), "--label", "ab1", "--workspace", repo.Root]));

        var folder = Path.Combine(repo.Root, ".vise", "cache", "bench", "ab1", "ab");
        var clone = Path.Combine(folder, "bound-careful-1");
        Assert.Contains("[]", System.IO.File.ReadAllText(Path.Combine(clone, ".vise", "vise.json")), StringComparison.Ordinal);
        Assert.Contains("\"rounds\":3", System.IO.File.ReadAllText(Path.Combine(clone, ".vise", "vise.json")), StringComparison.Ordinal);
        Assert.Equal(3, careful.Requests.Count);
        Assert.Contains("+    return 0.1 if quantity >= 10 else 0.0",
            System.IO.File.ReadAllText(Path.Combine(clone, ".vise", "sessions", "bound-careful-1", "changes.diff")), StringComparison.Ordinal);
        Assert.Equal(2, quick.Requests.Count);

        Assert.Equal(0, await Vise(["bench", "blind", "--label", "ab1", "--workspace", repo.Root]));
        var grading = Directory.GetFiles(Path.Combine(folder, "grading-blind")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(6, grading.Count);
        Assert.All(grading, f => Assert.Matches(@"^R\d{3}\.(diff|final\.md|tests\.txt)$", f));
        var diffs = Directory.GetFiles(Path.Combine(folder, "grading-blind"), "*.diff").Select(System.IO.File.ReadAllText).ToList();
        Assert.All(diffs, d => Assert.Contains("+    return 0.1 if quantity >= 10 else 0.0", d, StringComparison.Ordinal));
        Assert.All(Directory.GetFiles(Path.Combine(folder, "grading-blind")).Select(System.IO.File.ReadAllText),
            text => Assert.DoesNotContain("careful", text, StringComparison.Ordinal));
        var key = System.IO.File.ReadAllText(Path.Combine(folder, "key-not-for-grader", "key.md"));
        Assert.Contains("| bound-careful-1 |", key, StringComparison.Ordinal);
        Assert.Contains("| bound-quick-1 |", key, StringComparison.Ordinal);
        Assert.Equal(baseRevision, repo.Git("rev-parse", "HEAD").Trim());
    }

    // Eight lines, the rule on the last one.
    private static string Discount(string bound) =>
        $"# Bulk discount: more than ten items get 10% off.\n#\n#\n#\n#\n\ndef bulk_discount(quantity):\n    return 0.1 if quantity {bound} else 0.0\n";

    private void Providers(string url) => Providers(("scripted-review", url));

    private void Providers(params (string Name, string Url)[] providers)
    {
        System.IO.File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray([.. providers.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["api"] = "openAi", ["url"] = p.Url, ["model"] = "scripted" })]),
            ["pool"] = new JsonObject { ["switchAfter"] = 0 },
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        foreach (var (name, _) in providers)
        {
            System.IO.File.WriteAllText(Path.Combine(home, "keys", name), "test-key");
        }
    }

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, Token);
}
