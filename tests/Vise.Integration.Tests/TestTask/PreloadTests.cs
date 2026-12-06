using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>What a new run's first request carries: the brief's named files read in advance, and the terse part when asked.</summary>
[Collection(ViseHome.Collection)]
public sealed class PreloadTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-preload-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");
    private readonly GitRepo repo = new();

    public PreloadTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        repo.Dispose();
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_run_starts_with_what_its_brief_names_and_terse_reasoning_only_when_asked(bool terse)
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop", "pricing"));
        repo.Write("shop/pricing/discount.py", string.Concat(Enumerable.Range(1, 40).Select(n => $"line_{n} = {n}\n")));
        repo.Write("shop/pricing/notes.md", "# Notes\n");
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"),
            new JsonObject { ["gates"] = new JsonArray(), ["prompts"] = new JsonObject { ["terse"] = terse } }.ToJsonString());
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"), "Look at `shop/pricing/discount.py:30` and notes.md, not missing.py.\n");
        Assert.Equal(0, await Vise(["init", "--workspace", repo.Root]));
        repo.Commit();
        using var model = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: done")]);
        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted", ["api"] = "openAi", ["url"] = model.Url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", "scripted"), "test-key");

        Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "scripted", "--workspace", repo.Root]));

        var request = JsonNode.Parse(model.Requests[0])!["messages"]!.AsArray();
        var system = request[0]!.ToJsonString(Relaxed);
        var task = request[1]!.ToJsonString(Relaxed);
        Assert.Contains("# Read for you before your first step", task, StringComparison.Ordinal);
        Assert.Contains("line_20 = 20", task, StringComparison.Ordinal);
        Assert.Contains("line_40 = 40", task, StringComparison.Ordinal);
        Assert.DoesNotContain("line_19 = 19", task, StringComparison.Ordinal);
        Assert.Contains("# Notes", task, StringComparison.Ordinal);
        Assert.Equal(terse, system.Contains("Be brief in your private reasoning", StringComparison.Ordinal));

        var transcript = Directory.GetFiles(Path.Combine(repo.Root, ".vise", "sessions", "task"), "*.transcript.jsonl").Single();
        var lines = File.ReadAllLines(transcript);
        Assert.Equal(2, lines.Length);
        Assert.Contains("# Read for you before your first step", lines[0], StringComparison.Ordinal);
        Assert.Contains("STATUS: done", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Names_the_tools_may_not_read_and_line_numbers_past_any_file_do_not_stop_the_run()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write("shop/discount.py", "rate = 1\n");
        repo.Write("shop/vise.json", "{ \"marker\": \"zq_stand_in\" }\n");
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"),
            "See `.vise/vise.json`, `bin/out.cs`, `../outside.cs` and `shop/discount.py:99999999999`.\n");
        Assert.Equal(0, await Vise(["init", "--workspace", repo.Root]));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), """{ "gates": [] }""");
        repo.Commit();
        using var model = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: done")]);
        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted", ["api"] = "openAi", ["url"] = model.Url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", "scripted"), "test-key");

        Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "scripted", "--workspace", repo.Root]));

        var task = JsonNode.Parse(model.Requests[0])!["messages"]![1]!.ToJsonString(Relaxed);
        Assert.Contains("rate = 1", task, StringComparison.Ordinal);
        Assert.DoesNotContain("zq_stand_in", task, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lines_read_in_advance_are_a_pointer_when_read_again_and_other_lines_are_shown()
    {
        repo.Write("discount.py", string.Concat(Enumerable.Range(1, 40).Select(n => $"line_{n} = {n}\n")));
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"), "Look at `discount.py:30`.\n");
        Assert.Equal(0, await Vise(["init", "--workspace", repo.Root]));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), """{ "gates": [] }""");
        repo.Commit();
        using var model = new ScriptedModelServer([
            ScriptedModelServer.ToolCall("r1", "read", new JsonObject { ["path"] = "discount.py", ["start_line"] = 25, ["end_line"] = 35 }),
            ScriptedModelServer.ToolCall("r2", "read", new JsonObject { ["path"] = "discount.py", ["start_line"] = 1, ["end_line"] = 5 }),
            ScriptedModelServer.Text("STATUS: done"),
        ]);
        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted", ["api"] = "openAi", ["url"] = model.Url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", "scripted"), "test-key");

        Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "scripted", "--workspace", repo.Root]));

        var again = JsonNode.Parse(model.Requests[1])!["messages"]!.AsArray()[^1]!.ToJsonString(Relaxed);
        Assert.Contains("Nothing new: discount.py lines 25-35", again, StringComparison.Ordinal);
        Assert.DoesNotContain("line_30 = 30", again, StringComparison.Ordinal);
        var other = JsonNode.Parse(model.Requests[2])!["messages"]!.AsArray()[^1]!.ToJsonString(Relaxed);
        Assert.Contains("line_3 = 3", other, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4_000)]
    [InlineData(0)]
    public async Task What_the_lines_read_in_advance_use_from_other_files_follows_as_a_map(int mapChars)
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write("shop/cart.py", "from shop.pricing import bulk_rate\n\n\ndef total(items):\n    return bulk_rate(len(items))\n");
        repo.Write("shop/pricing.py", "def bulk_rate(count: int) -> float:\n    \"\"\"The rate for an order of this size.\"\"\"\n    return 0.9 if count > 10 else 1.0\n");
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"), "Fix `shop/cart.py:5`.\n");
        Assert.Equal(0, await Vise(["init", "--workspace", repo.Root]));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"),
            new JsonObject { ["gates"] = new JsonArray(), ["prompts"] = new JsonObject { ["preloadMapChars"] = mapChars } }.ToJsonString());
        repo.Commit();
        using var model = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: done")]);
        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted", ["api"] = "openAi", ["url"] = model.Url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", "scripted"), "test-key");

        Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "scripted", "--workspace", repo.Root]));

        var task = JsonNode.Parse(model.Requests[0])!["messages"]![1]!["content"]!.GetValue<string>();
        Assert.Contains("5\t    return bulk_rate(len(items))\n", task, StringComparison.Ordinal);
        Assert.Equal(mapChars > 0, task.Contains(
            "# Related code map (signatures and line ranges)\n\nWhat the lines above use from other files, the most telling first. Read one whole with its "
            + "doc comment by its symbol: read {\"path\": \"shop/pricing.py\", \"symbol\": \"bulk_rate\"}.\n"
            + "\nshop/pricing.py (3 lines)\n1-3  function def bulk_rate(count: int) -> float  // The rate for an order of this size.\n",
            StringComparison.Ordinal));
        Assert.DoesNotContain("def total(items)  //", task, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Fix `shop/cart.py` and `shop/pricing.py`.")]
    [InlineData("Fix `shop/pricing.py`.")]
    public async Task A_file_shown_by_its_outline_feeds_the_map_and_is_not_repeated_in_it(string brief)
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "shop"));
        repo.Write("shop/money.py", "class Money:\n    \"\"\"An amount of money.\"\"\"\n    pass\n");
        repo.Write("shop/cart.py", "from shop.pricing import bulk_rate\n\n\ndef total(items):\n    return bulk_rate(len(items))\n");
        repo.Write("shop/pricing.py", "def bulk_rate(count: int) -> float:\n    return 0.9\n\n\ndef discount(price: Money) -> Money:\n    return price\n"
            + string.Concat(Enumerable.Range(1, 20).Select(n => $"\n\ndef rule_{n}():\n    return {n}\n")));
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"), brief + "\n");
        Assert.Equal(0, await Vise(["init", "--workspace", repo.Root]));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"),
            new JsonObject { ["gates"] = new JsonArray(), ["tools"] = new JsonObject { ["read"] = new JsonObject { ["outlineOverChars"] = 300 } } }.ToJsonString());
        repo.Commit();
        using var model = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: done")]);
        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray(new JsonObject { ["name"] = "scripted", ["api"] = "openAi", ["url"] = model.Url, ["model"] = "scripted" }),
        }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", "scripted"), "test-key");

        Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "scripted", "--workspace", repo.Root]));

        var task = JsonNode.Parse(model.Requests[0])!["messages"]![1]!["content"]!.GetValue<string>();
        Assert.Contains("too big to read whole", task, StringComparison.Ordinal);
        var at = task.IndexOf("# Related code map", StringComparison.Ordinal);
        Assert.True(at >= 0, task);
        var map = task[at..];
        Assert.Contains("\nshop/money.py (3 lines)\n1-3  class Money  // An amount of money.\n", map, StringComparison.Ordinal);
        Assert.DoesNotContain("shop/pricing.py (", map, StringComparison.Ordinal);
    }

    private static readonly JsonSerializerOptions Relaxed =new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, Token);
}
