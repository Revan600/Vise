using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.Review;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>
/// The reviewer bench: work with a planted defect (or right work) from <c>tests/fixtures/review-bench</c>, reviewed by a
/// live model through <c>vise review</c>, several runs per case. A defect is found when a finding points at one of the
/// expected places (within three lines); right work passes when the review is green.
/// <para>
/// <c>VISE_BENCH_PROVIDER</c> (from the user's providers.json), <c>VISE_BENCH_RUNS</c> (3), <c>VISE_BENCH_CASES</c>
/// (comma-separated, default all), <c>VISE_BENCH_REPORT</c> (a Markdown file).
/// </para>
/// </summary>
[Collection(ViseHome.Collection)]
public sealed class ReviewBench : IDisposable
{
    private const string Author = "bench-author";
    private const int Slack = 3;
    private readonly string home = Directory.CreateTempSubdirectory("vise-bench-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");

    public ReviewBench() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private sealed record Expected(string Path, int From, int To);

    private sealed record RunResult(int Exit, bool Hit, int Extra, double Cost, string Note);

    [Fact(Explicit = true)]
    public async Task Run_the_review_bench()
    {
        var provider = Environment.GetEnvironmentVariable("VISE_BENCH_PROVIDER") ?? "openrouter-deepseek";
        var runs = int.Parse(Environment.GetEnvironmentVariable("VISE_BENCH_RUNS") ?? "3", CultureInfo.InvariantCulture);
        var report = Environment.GetEnvironmentVariable("VISE_BENCH_REPORT") ?? Path.Combine(Path.GetTempPath(), "vise-review-bench.md");
        var root = Path.Combine(AppContext.BaseDirectory, "fixtures", "review-bench");
        var only = (Environment.GetEnvironmentVariable("VISE_BENCH_CASES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var cases = Directory.GetDirectories(root).Select(Path.GetFileName).Where(c => only.Length == 0 || only.Contains(c)).Order(StringComparer.Ordinal).ToList();
        Providers();

        // Authors one at a time (they share the scripted provider entry), then the live reviews in parallel.
        var prepared = new List<(string Name, GitRepo Repo, List<Expected> Expected)>();
        foreach (var name in cases)
        {
            prepared.Add(await Prepare(name!, Path.Combine(root, name!)));
        }

        using var gate = new SemaphoreSlim(4);
        var results = await Task.WhenAll(prepared.Select(async c =>
        {
            await gate.WaitAsync(TestContext.Current.CancellationToken);
            try
            {
                return (c.Name, Runs: await Review(c.Repo, c.Expected, provider, runs));
            }
            finally
            {
                gate.Release();
                c.Repo.Dispose();
            }
        }));

        var text = new StringBuilder($"# Review bench: {provider}, {runs} run(s) per case\n\n| Case | Kind | Right | Extra findings | Unusable | USD |\n|---|---|---|---|---|---|\n");
        foreach (var (name, caseRuns) in results)
        {
            var clean = name.EndsWith("-clean", StringComparison.Ordinal);
            text.Append(CultureInfo.InvariantCulture,
                $"| {name} | {(clean ? "right work" : "defect")} | {caseRuns.Count(r => r.Hit)}/{caseRuns.Count} | {caseRuns.Sum(r => r.Extra)} | {caseRuns.Count(r => r.Exit == 3)} | {caseRuns.Sum(r => r.Cost):0.0000} |\n");
        }

        var all = results.SelectMany(r => r.Runs).ToList();
        text.Append(CultureInfo.InvariantCulture,
            $"\nRight: {all.Count(r => r.Hit)}/{all.Count}; cost {all.Sum(r => r.Cost):0.0000} USD.\n\n## Runs\n\n");
        foreach (var (name, caseRuns) in results)
        {
            foreach (var run in caseRuns)
            {
                text.Append($"- {name}: {(run.Hit ? "right" : "WRONG")} - {run.Note}\n");
            }
        }

        File.WriteAllText(report, text.ToString());
    }

    private async Task<(string, GitRepo, List<Expected>)> Prepare(string name, string folder)
    {
        var repo = new GitRepo();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder, "base"), "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(repo.Root, Path.GetRelativePath(Path.Combine(folder, "base"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path);
        }

        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"),
            new JsonObject { ["tests"] = new JsonObject { ["command"] = "python -c pass", ["files"] = new JsonArray("tests/**") }, ["gates"] = new JsonArray() }.ToJsonString());
        File.WriteAllText(Path.Combine(repo.Root, "brief.md"), "Do the change.\n");
        Assert.Equal(0, await Vise(["init", "--workspace", repo.Root]));
        repo.Commit();

        var edits = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "work.json")))!.AsArray().OfType<JsonObject>().ToList();
        using (var author = new ScriptedModelServer(
            [.. edits.Select((e, i) => ScriptedModelServer.ToolCall($"e{i}", "edit", new JsonObject { ["path"] = e["path"]!.ToString(), ["old_string"] = e["old"]!.ToString(), ["new_string"] = e["new"]!.ToString() })),
             ScriptedModelServer.Text("STATUS: done")]))
        {
            AddScripted(author.Url);
            Assert.Equal(0, await Vise(["run", "--zone", "task", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", Author, "--workspace", repo.Root]));
        }

        var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "expect.json")))!.AsArray().OfType<JsonObject>()
            .Select(e => new Expected(e["path"]!.ToString(), e["from"]!.GetValue<int>(), e["to"]!.GetValue<int>())).ToList();
        return (name, repo, expected);
    }

    private static async Task<List<RunResult>> Review(GitRepo repo, List<Expected> expected, string provider, int runs)
    {
        var reviews = Path.Combine(repo.Root, ".vise", "sessions", "task", "review", "round-1");
        var results = new List<RunResult>();
        for (var run = 0; run < runs; run++)
        {
            var before = Directory.Exists(reviews) ? Directory.GetFiles(reviews, "*.md").ToHashSet() : [];
            var exit = await Vise(["review", "--zone", "task", "--provider", provider, "--workspace", repo.Root]);
            var reply = Directory.Exists(reviews) ? Directory.GetFiles(reviews, "*.md").Where(f => !before.Contains(f)).Select(File.ReadAllText).FirstOrDefault() ?? "" : "";
            var journal = Directory.Exists(reviews) ? Directory.GetFiles(reviews, "*.jsonl").OrderBy(File.GetLastWriteTimeUtc).LastOrDefault() : null;
            results.Add(Score(exit, reply, expected, journal));
        }

        return results;
    }

    private static RunResult Score(int exit, string reply, List<Expected> expected, string? journal)
    {
        var cost = journal is null ? 0 : File.ReadLines(journal).Select(l => JsonNode.Parse(l)!.AsObject())
            .Where(e => e["type"]?.ToString() == "runner_end").Select(e => e["costUsd"]?.GetValue<double>() ?? 0).LastOrDefault();
        if (exit == 3)
        {
            return new RunResult(exit, false, 0, cost, "no usable review");
        }

        var findings = ReviewAnswer.Parse(reply, [], _ => int.MaxValue).Findings;
        // WHERE is path:line or path:from-to; a hit overlaps the expected lines within the slack.
        bool At(ReviewFinding f, Expected e)
        {
            var colon = f.Where.LastIndexOf(':');
            if (colon <= 0 || f.Where[..colon] != e.Path)
            {
                return false;
            }

            var lines = f.Where[(colon + 1)..].Split('-');
            return int.TryParse(lines[0], out var from) && int.TryParse(lines[^1], out var to)
                && from <= e.To + Slack && to >= e.From - Slack;
        }

        var hits = findings.Where(f => expected.Any(e => At(f, e))).ToList();
        var extra = findings.Count - hits.Count;
        var note = findings.Count == 0 ? "green" : string.Join("; ", findings.Select(f => $"{f.Where} ({f.Class}) {f.What}"));
        return expected.Count == 0
            ? new RunResult(exit, findings.Count == 0, extra, cost, note)
            : new RunResult(exit, hits.Count > 0, extra, cost, note);
    }

    private void Providers()
    {
        var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vise", "providers.json");
        var providers = File.Exists(user) ? JsonNode.Parse(File.ReadAllText(user))!["providers"]!.AsArray().DeepClone().AsArray() : [];
        File.WriteAllText(Path.Combine(home, "providers.json"), new JsonObject { ["providers"] = providers }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", Author), "test-key");
    }

    // Each case's author answers on its own port; the providers file names the port of the case being set up.
    private readonly Lock providersLock = new();

    private void AddScripted(string url)
    {
        lock (providersLock)
        {
            var file = Path.Combine(home, "providers.json");
            var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            var list = json["providers"]!.AsArray();
            foreach (var old in list.OfType<JsonObject>().Where(p => p["name"]?.ToString() == Author).ToList())
            {
                list.Remove(old);
            }

            list.Add(new JsonObject { ["name"] = Author, ["api"] = "openAi", ["url"] = url, ["model"] = "scripted-author" });
            File.WriteAllText(file, json.ToJsonString());
        }
    }

    private static Task<int> Vise(string[] args) => CliApplication.Create().Parse(args).InvokeAsync(null, TestContext.Current.CancellationToken);
}
