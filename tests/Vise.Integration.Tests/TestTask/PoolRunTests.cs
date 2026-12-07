using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Cli;
using Vise.Cli.Commands;
using Vise.Cli.Running;
using Vise.Events.Runs;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>Runs through the real command line on scripted providers: seats, a provider that fails, vise stop and vise watch.</summary>
[Collection(ViseHome.Collection)]
public sealed partial class PoolRunTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-pool-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");
    private readonly List<GitRepo> repos = [];

    public PoolRunTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        foreach (var repo in repos)
        {
            repo.Dispose();
        }

        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Four_runs_on_a_provider_with_two_seats_take_turns_and_all_end_ok()
    {
        using var model = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: done")], TimeSpan.FromSeconds(2));
        Providers(new JsonObject { ["name"] = "shared", ["url"] = model.Url, ["maxConcurrent"] = 2 });
        var work = new List<GitRepo>();
        for (var i = 0; i < 4; i++)
        {
            work.Add(await Workspace());
        }

        var exits = await Task.WhenAll(work.Select(r => Run(r, "shared")));

        Assert.Equal([0, 0, 0, 0], exits);
        var spans = work.Select(r => Journal(r)).Select(j => (Seat: Time(j, "seat"), End: Time(j, "runner_end"))).ToList();
        var mostAtOnce = spans.Max(s => spans.Count(o => o.Seat <= s.Seat && s.Seat < o.End));
        Assert.Equal(2, mostAtOnce);
        Assert.Equal(2, work.Count(r => Events(Journal(r)).Any(e => e["type"]!.ToString() == "seat_wait")));
        Assert.Equal(2, work.Select(r => Events(Journal(r)).Single(e => e["type"]!.ToString() == "seat")["seat"]!.GetValue<int>()).Max() + 1);
    }

    [Fact]
    public async Task A_failing_provider_hands_the_conversation_to_the_next_and_cools_down()
    {
        using var broken = new ScriptedModelServer([ScriptedModelServer.Error(502)]);
        using var good = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: done")]);
        Providers(new JsonObject { ["name"] = "broken", ["url"] = broken.Url }, new JsonObject { ["name"] = "good", ["url"] = good.Url });
        var repo = await Workspace();

        Assert.Equal(0, await Run(repo, "broken"));

        var events = Events(Journal(repo));
        var moved = Assert.Single(events, e => e["type"]!.ToString() == "provider_switch");
        Assert.Equal(("broken", "good", 1), (moved["from"]!.ToString(), moved["to"]!.ToString(), moved["step"]!.GetValue<int>()));
        Assert.Contains("502", moved["reason"]!.ToString(), StringComparison.Ordinal);
        Assert.Single(broken.Requests);
        Assert.Single(good.Requests);
        Assert.Equal("broken", events.Single(e => e["type"]!.ToString() == "session")["provider"]!.ToString());
        Assert.Single(events, e => e["type"]!.ToString() == "response");

        var watch = WatchCommand.Render(null, DateTimeOffset.UtcNow);
        Assert.Contains("COOLING (1)", watch, StringComparison.Ordinal);
        Assert.Matches(CoolingLine(), watch);
    }

    [Fact]
    public async Task Without_another_provider_the_failure_ends_the_run()
    {
        using var broken = new ScriptedModelServer([ScriptedModelServer.Error(401)]);
        Providers(new JsonObject { ["name"] = "broken", ["url"] = broken.Url });
        var repo = await Workspace();

        Assert.Equal(1, await Run(repo, "broken"));
        Assert.DoesNotContain(Events(Journal(repo)), e => e["type"]!.ToString() == "provider_switch");
    }

    [Fact]
    public async Task Vise_stop_winds_a_run_down_and_its_journal_ends_stopped()
    {
        using var slow = new ScriptedModelServer([ScriptedModelServer.Text("STATUS: done")], TimeSpan.FromMinutes(5));
        Providers(new JsonObject { ["name"] = "slow", ["url"] = slow.Url });
        var repo = await Workspace();
        var run = Run(repo, "slow", zone: "slow-zone");
        while (slow.Requests.Count == 0)
        {
            await Task.Delay(100, Token);
        }

        var watch = WatchCommand.Render("slow-zone", DateTimeOffset.UtcNow);
        Assert.Contains("RUNS (1)", watch, StringComparison.Ordinal);
        Assert.Contains("waiting for the model", watch, StringComparison.Ordinal);

        Assert.Equal(0, await Vise(["stop", "slow-*", "--list"]));
        Assert.False(run.IsCompleted);
        Assert.Equal(0, await Vise(["stop", "slow-*"]));

        Assert.Equal(RunControls.StoppedExit, await run.WaitAsync(TimeSpan.FromSeconds(30), Token));
        var last = Events(Journal(repo, "slow-zone"))[^1];
        Assert.Equal(("runner_end", "stopped"), (last["type"]!.ToString(), last["status"]!.ToString()));
        Assert.Empty(RunControls.Registry().Live());
        Assert.Equal(1, await Vise(["stop", "slow-*"]));
    }

    [Fact]
    public async Task Provider_defaults_to_the_pool_and_continue_resumes_without_a_brief()
    {
        using var first = new ScriptedModelServer([ScriptedModelServer.Text("Waiting.\nSTATUS: blocked")]);
        Providers(new JsonObject { ["name"] = "pooled", ["url"] = first.Url });
        var repo = await Workspace();

        // No --provider: picks from the pool.
        Assert.Equal(1, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--workspace", repo.Root]));
        Assert.Single(first.Requests);

        // --fresh without --brief is refused before touching the saved conversation.
        Assert.Equal(2, await Vise(["continue", "--zone", "task", "--fresh", "--workspace", repo.Root]));
        Assert.True(File.Exists(Path.Combine(repo.Root, ".vise", "sessions", "task", "conversation.jsonl")));

        // No --brief and no --provider: resumes the saved conversation from the pool.
        using var resumed = new ScriptedModelServer([ScriptedModelServer.Text("Finished.\nSTATUS: done")]);
        Providers(new JsonObject { ["name"] = "pooled", ["url"] = resumed.Url });
        Assert.Equal(0, await Vise(["continue", "--zone", "task", "--workspace", repo.Root]));
        Assert.Single(resumed.Requests);
        Assert.Contains("Say done.", resumed.Requests[0], StringComparison.Ordinal);
        Assert.Contains("# Resume", resumed.Requests[0], StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^\s+broken\s+until .*502", RegexOptions.Multiline)]
    private static partial Regex CoolingLine();

    private async Task<GitRepo> Workspace()
    {
        var repo = new GitRepo();
        repos.Add(repo);
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), """{"gates": []}""");
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"), "Say done.\n");
        Assert.Equal(0, await Vise(["init", "--workspace", repo.Root]));
        repo.Commit();
        return repo;
    }

    private static Task<int> Run(GitRepo repo, string provider, string zone = "task") =>
        Vise(["run", "--zone", zone, "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", provider, "--workspace", repo.Root]);

    private void Providers(params JsonObject[] providers)
    {
        foreach (var provider in providers)
        {
            provider["api"] = "openAi";
            provider["model"] = "scripted";
            Directory.CreateDirectory(Path.Combine(home, "keys"));
            File.WriteAllText(Path.Combine(home, "keys", provider["name"]!.ToString()), "test-key");
        }

        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject
        {
            ["providers"] = new JsonArray([.. providers]),
            ["pool"] = new JsonObject { ["switchAfter"] = 1 },
        }.ToJsonString());
    }

    // The run's own journal, not the conversation and not a reviewer's.
    private static string Journal(GitRepo repo, string zone = "task") =>
        Directory.GetFiles(Path.Combine(repo.Root, ".vise", "sessions", zone), "*.jsonl").Single(f => StampedJournal().IsMatch(Path.GetFileName(f)));

    [GeneratedRegex(@"^\d{8}-\d{6}\.jsonl$")]
    private static partial Regex StampedJournal();

    private static List<JsonObject> Events(string journal) => [.. Journals.All(journal)];

    private static DateTimeOffset Time(string journal, string type) =>
        DateTimeOffset.Parse(Events(journal).Single(e => e["type"]!.ToString() == type)["ts"]!.ToString(), CultureInfo.InvariantCulture);

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, Token);
}
