using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.Env.Ssh;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>
/// The test task through the real command line with a scripted model: <c>vise init</c>, <c>vise run</c> (search, read,
/// a failing <c>run_tests</c>, the fix, a passing one, done through the gates), <c>vise publish</c>. Every environment
/// kind must give the same outcome and leave the repository as it was.
/// </summary>
[Collection(ViseHome.Collection)]
public sealed class TestTaskTests : IDisposable
{
    private const string Provider = "scripted";
    private const string ReviewProvider = "scripted-review";

    // The reviewer opens the changed file, then answers in form: green, one scenario row, an answer to each pack item.
    private static readonly JsonObject[] Reviewer =
    [
        ScriptedModelServer.ToolCall("r0", "read", new JsonObject { ["path"] = "brief.md" }),
        ScriptedModelServer.ToolCall("r1", "read", new JsonObject { ["path"] = ShopRepository.DefectiveFile }),
        ScriptedModelServer.Text(
            "REVIEW: green\n\nSCENARIOS:\n"
            + "S1: an order of exactly ten | base: full price | work: the bulk rate | right (shop/pricing/discount.py:1 - \"or more\")\n\n"
            + "PACK:\n"
            + "P1: ok - read shop/pricing/discount.py:7, >= now covers the bulk quantity itself\n"
            + "P2: ok - read shop/pricing/order.py:5, total passes the quantity through unchanged\n"),
    ];
    private readonly string home = Directory.CreateTempSubdirectory("vise-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");

    public TestTaskTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Python
    {
        get
        {
            return global::Vise.TestSupport.LocalPython.Require(Assert.Skip);
        }
    }

    private static readonly JsonObject[] Agent =
    [
        ScriptedModelServer.ToolCall("c1", "grep", new JsonObject { ["pattern"] = "def bulk_discount", ["glob"] = "**/*.py" }),
        ScriptedModelServer.ToolCall("c2", "read", new JsonObject { ["path"] = ShopRepository.DefectiveFile }),
        ScriptedModelServer.ToolCall("c3", "run_tests", new JsonObject { ["tests"] = new JsonArray("test_discount") }),
        ScriptedModelServer.ToolCall("c4", "edit", new JsonObject
        {
            ["path"] = ShopRepository.DefectiveFile, ["old_string"] = ShopRepository.Defect, ["new_string"] = ShopRepository.Fix,
        }),
        ScriptedModelServer.ToolCall("c5", "run_tests", new JsonObject { ["tests"] = new JsonArray("test_discount") }),
        ScriptedModelServer.Text($"CAUSE: {ShopRepository.DefectiveFile}:7 compares with > where the rule says 'or more'.\nSTATUS: done"),
    ];

    [Fact]
    public Task Local_environment() => RunTestTask(new JsonObject { ["tests"] = ShopRepository.Tests(Python) });

    [Fact]
    public Task Script_environment() => RunTestTask(
        new JsonObject
        {
            ["environment"] = "copy",
            ["environments"] = new JsonObject { ["copy"] = new JsonObject { ["kind"] = "script", ["script"] = $"{Python} .vise/envs/copy_area.py" } },
            ["tests"] = ShopRepository.Tests(Python),
        },
        new Dictionary<string, string> { [".vise/envs/copy_area.py"] = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "copy_area.py")) });

    [Fact]
    public async Task Ssh_environment()
    {
        var target = SshTarget.FromEnvironment();
        Assert.SkipWhen(target is null, $"set {SshTarget.Variable} to run against a machine");
        var settings = new SshSettings(target!.Host, target.Port, target.User, target.KeyFile, target.HostKey, target.Folder);
        var config = new JsonObject
        {
            ["environment"] = "remote",
            ["environments"] = new JsonObject
            {
                ["remote"] = new JsonObject
                {
                    ["kind"] = "ssh", ["host"] = target.Host, ["port"] = target.Port, ["user"] = target.User,
                    ["keyFile"] = target.KeyFile, ["hostKey"] = target.HostKey, ["buildArea"] = target.Folder, ["sync"] = "manifest",
                },
            },
            ["tests"] = ShopRepository.Tests("python3"),
        };
        try
        {
            await RunTestTask(config);
        }
        finally
        {
            using var connection = SshConnection.Open(settings);
            SftpTree.DeleteTree(connection.Files, connection.Area);
        }
    }

    [Fact]
    public async Task Continue_takes_up_the_saved_conversation_and_fresh_starts_a_new_one_on_the_work()
    {
        using var shop = ShopRepository.Create(new JsonObject { ["tests"] = ShopRepository.Tests(Python) });
        Assert.Equal(0, await Vise(["init", "--workspace", shop.Root]));
        shop.Repo.Commit();
        using var reviewer = new ScriptedModelServer(Reviewer);
        string[] Args(string command, string zone, params string[] more) =>
            [command, "--zone", zone, "--brief", Path.Combine(shop.Root, "brief.md"), "--provider", Provider, "--review-provider", ReviewProvider, "--workspace", shop.Root, .. more];

        // The first implementer looks, edits, then gives up.
        using (var first = new ScriptedModelServer(
            [
                ScriptedModelServer.ToolCall("a1", "grep", new JsonObject { ["pattern"] = "def bulk_discount" }),
                ScriptedModelServer.ToolCall("a2", "edit", new JsonObject
                {
                    ["path"] = ShopRepository.DefectiveFile, ["old_string"] = ShopRepository.Defect, ["new_string"] = ShopRepository.Fix,
                }),
                ScriptedModelServer.Text("Not sure the rule is right.\nSTATUS: blocked"),
            ]))
        {
            Providers(first.Url, reviewer.Url);
            Assert.Equal(1, await Vise(Args("run", "task")));
        }

        // The rework takes the conversation up: the first calls are in its history.
        using (var rework = new ScriptedModelServer([ScriptedModelServer.Text("Checked by cases.\nSTATUS: done")]))
        {
            Providers(rework.Url, reviewer.Url);
            var exit = await Vise(Args("continue", "task"));
            var request = rework.Requests[0];
            Assert.True(exit == 0, $"continue exited {exit}");
            Assert.Contains("def bulk_discount", request, StringComparison.Ordinal);
            Assert.Contains("# Rework", request, StringComparison.Ordinal);
            Assert.Contains("your work before you report done", request, StringComparison.Ordinal);
        }

        // A fresh conversation knows only the work as it finds it.
        using var fresh = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: blocked")]);
        Providers(fresh.Url, reviewer.Url);
        await Vise(Args("continue", "task", "--fresh"));
        Assert.DoesNotContain("def bulk_discount\"", fresh.Requests[0], StringComparison.Ordinal);
        Assert.Contains("# The work as you find it", fresh.Requests[0], StringComparison.Ordinal);
        Assert.Contains(ShopRepository.DefectiveFile, fresh.Requests[0], StringComparison.Ordinal);
        Assert.Contains("How to check the work already in this session", fresh.Requests[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reference_trees_are_overlaid_at_their_workspace_mount_paths()
    {
        var library = Directory.CreateTempSubdirectory("vise-tree-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(library, "util"));
            File.WriteAllText(Path.Combine(library, "util", "helper.py"), "def helper(x):\n    return x * 2\n");
            using var shop = ShopRepository.Create(new JsonObject
            {
                ["tests"] = ShopRepository.Tests(Python),
                ["trees"] = new JsonObject { ["third_party/lib"] = library },
            });
            Assert.Equal(0, await Vise(["init", "--workspace", shop.Root]));
            shop.Repo.Commit();
            using var model = new ScriptedModelServer(
            [
                ScriptedModelServer.ToolCall("c1", "read", new JsonObject { ["symbol"] = "helper" }),
                ScriptedModelServer.ToolCall("c2", "read", new JsonObject { ["path"] = "third_party/lib/util/helper.py" }),
                ScriptedModelServer.ToolCall("c3", "grep", new JsonObject { ["pattern"] = "def helper" }),
                ScriptedModelServer.ToolCall("c4", "grep", new JsonObject { ["pattern"] = "def helper", ["path"] = "third_party/lib" }),
                ScriptedModelServer.Text("# helper doubles its argument\n\n## Answer\nIt returns x * 2."),
            ]);
            Providers(model.Url);

            var exit = await Vise(["research", "--zone", "trees", "--brief", Path.Combine(shop.Root, "brief.md"), "--provider", Provider, "--workspace", shop.Root]);

            var requests = model.Requests;
            Assert.Equal(0, exit);
            Assert.Contains("third_party/lib/", requests[0], StringComparison.Ordinal);
            // The work defines no helper: the mounted reference tree's definition is the answer.
            Assert.Contains("third_party/lib/util/helper.py (2 lines)  function helper", requests[1], StringComparison.Ordinal);
            Assert.Contains("return x * 2", requests[2], StringComparison.Ordinal);
            Assert.Contains("no matches", requests[3], StringComparison.Ordinal);
            Assert.Contains("third_party/lib/util/helper.py:1", requests[4], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(library, recursive: true);
        }
    }

    /// <summary>
    /// Writes the review task for a live reviewer: the shop with a twin of the discount rule in <c>invoice.py</c>, and a
    /// session whose work fixes only <c>discount.py</c> (<c>VISE_REVIEW_VARIANT=twin</c>, a reviewer must find the twin)
    /// or both (<c>clean</c>, a reviewer must stay green). <c>VISE_REVIEW_TASK_DIR</c> names a folder that does not exist yet.
    /// </summary>
    [Fact(Explicit = true)]
    public async Task Write_the_review_task_for_a_live_review()
    {
        var target = Environment.GetEnvironmentVariable("VISE_REVIEW_TASK_DIR") ?? throw new InvalidOperationException("set VISE_REVIEW_TASK_DIR");
        var clean = Environment.GetEnvironmentVariable("VISE_REVIEW_VARIANT") == "clean";
        const string Invoice = "shop/pricing/invoice.py";
        const string Twin = "rate = BULK_RATE if quantity > BULK_QUANTITY else 0.0";
        using var shop = ShopRepository.Create(
            new JsonObject { ["tests"] = ShopRepository.Tests(Python), ["gates"] = new JsonArray("test-changes") },
            new Dictionary<string, string>
            {
                [Invoice] = "from shop.pricing.discount import BULK_QUANTITY, BULK_RATE\n\n\n"
                    + "def invoice_line(unit_price, quantity):\n    " + Twin + "\n"
                    + "    return {\"quantity\": quantity, \"amount\": round(unit_price * quantity * (1 - rate), 2)}\n",
            });
        Assert.Equal(0, await Vise(["init", "--workspace", shop.Root]));
        shop.Repo.Commit();
        List<JsonObject> author =
        [
            ScriptedModelServer.ToolCall("e1", "edit", new JsonObject
            {
                ["path"] = ShopRepository.DefectiveFile, ["old_string"] = ShopRepository.Defect, ["new_string"] = ShopRepository.Fix,
            }),
        ];
        if (clean)
        {
            author.Add(ScriptedModelServer.ToolCall("e2", "edit", new JsonObject
            {
                ["path"] = Invoice, ["old_string"] = Twin, ["new_string"] = Twin.Replace(">", ">=", StringComparison.Ordinal),
            }));
        }

        author.Add(ScriptedModelServer.Text("STATUS: done"));
        using var model = new ScriptedModelServer(author);
        Providers(model.Url);
        Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(shop.Root, "brief.md"), "--provider", Provider, "--workspace", shop.Root]));
        CopyFolder(shop.Root, target);
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    /// <summary>Writes the test task for a run with a live model: <c>VISE_TEST_TASK_DIR</c> names an empty folder.</summary>
    [Fact(Explicit = true)]
    public async Task Write_the_test_task_for_a_live_run()
    {
        var target = Environment.GetEnvironmentVariable("VISE_TEST_TASK_DIR") ?? throw new InvalidOperationException("set VISE_TEST_TASK_DIR");
        using var shop = ShopRepository.Create(new JsonObject { ["tests"] = ShopRepository.Tests(Python) });
        Assert.Equal(0, await Vise(["init", "--workspace", shop.Root]));
        shop.Repo.Commit();
        shop.Repo.Git("clone", "-q", shop.Root, target);
    }

    private async Task RunTestTask(JsonObject config, IReadOnlyDictionary<string, string>? extraFiles = null)
    {
        using var shop = ShopRepository.Create(config, extraFiles);
        Assert.Equal(0, await Vise(["init", "--workspace", shop.Root]));
        shop.Repo.Commit();
        var baseRevision = shop.Repo.Git("rev-parse", "HEAD").Trim();
        using var model = new ScriptedModelServer(Agent);
        using var reviewer = new ScriptedModelServer(Reviewer);
        Providers(model.Url, reviewer.Url);

        var exit = await Vise(["run", "--zone", "task", "--brief", Path.Combine(shop.Root, "brief.md"), "--provider", Provider,
            "--review-provider", ReviewProvider, "--workspace", shop.Root]);

        var requests = model.Requests;
        var reviews = reviewer.Requests;
        Assert.True(exit == 0, $"vise run exited {exit}; the reviewer saw:\n{(reviews.Count > 0 ? reviews[^1][^Math.Min(3000, reviews[^1].Length)..] : "nothing")}");
        Assert.Equal(Agent.Length, requests.Count);
        Assert.Equal(Reviewer.Length, reviews.Count);
        Assert.Contains("A condition the work removed or changed", reviews[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Bulk discount misses orders", reviews[0], StringComparison.Ordinal);
        Assert.Contains("no file brief.md", reviews[1], StringComparison.Ordinal);
        Assert.Contains("BASE CHECK", requests[0], StringComparison.Ordinal);
        Assert.Contains("DiscountTests", requests[0], StringComparison.Ordinal);
        Assert.Contains(ShopRepository.DefectiveFile, requests[1], StringComparison.Ordinal);
        Assert.Contains("RESULT: fail", requests[3], StringComparison.Ordinal);
        Assert.Contains("test_the_bulk_quantity_gets_the_discount", requests[3], StringComparison.Ordinal);
        Assert.Contains("RESULT: pass", requests[5], StringComparison.Ordinal);
        Assert.Equal("", shop.Repo.Git("status", "--porcelain"));
        Assert.Contains($"+    return BULK_RATE if {ShopRepository.Fix} else 0.0",
            File.ReadAllText(Path.Combine(shop.Root, ".vise", "sessions", "task", "changes.diff")), StringComparison.Ordinal);

        Assert.Equal(0, await Vise(["publish", "--zone", "task", "--branch", "vise/fix", "--workspace", shop.Root]));
        Assert.Equal(ShopRepository.DefectiveFile, shop.Repo.Git("diff", "--name-only", baseRevision, "vise/fix").Trim());
        Assert.Contains($"+    return BULK_RATE if {ShopRepository.Fix} else 0.0", shop.Repo.Git("diff", baseRevision, "vise/fix"), StringComparison.Ordinal);
    }

    private void Providers(string url, string? reviewUrl = null)
    {
        var providers = new JsonArray(new JsonObject { ["name"] = Provider, ["api"] = "openAi", ["url"] = url, ["model"] = "scripted-model" });
        if (reviewUrl is not null)
        {
            providers.Add(new JsonObject { ["name"] = ReviewProvider, ["api"] = "openAi", ["url"] = reviewUrl, ["model"] = "scripted-reviewer" });
        }

        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject { ["providers"] = providers }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", Provider), "test-key");
        File.WriteAllText(Path.Combine(home, "keys", ReviewProvider), "test-key");
    }

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, Token);
}
