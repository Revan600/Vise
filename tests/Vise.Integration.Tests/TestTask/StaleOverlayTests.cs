using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.Config.Sessions;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>
/// End-to-end reproduction of a workspace moving forward while an agent edits files in an overlay:
/// clean files rebase automatically before builds/gates, conflicts get git-style markers and resolve in one pass
/// without looping or duplicating main's edits, <c>read</c> with <c>from: "workspace"</c> exposes the live file,
/// the blind reviewer sees only the zone's own change, and <c>vise publish</c> lands cleanly on the moved base.
/// </summary>
[Collection(ViseHome.Collection)]
public sealed class StaleOverlayTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-stale-overlay-home-").FullName;
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");
    private readonly GitRepo repo = new();

    public StaleOverlayTests() => Environment.SetEnvironmentVariable("VISE_HOME", home);

    public void Dispose()
    {
        repo.Dispose();
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        Directory.Delete(home, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Overlay_rebases_cleanly_resolves_conflict_once_reviews_only_own_diff_and_publishes_on_moved_base()
    {
        var python = LocalPython.Require(Assert.Skip);
        repo.Write("lib.py", "def top():\n    return 1\n\n\ndef bottom():\n    return 10\n");
        repo.Write("cases.py", "CASES = [\n    'a',\n]\n");
        repo.Write("test_all.py", "import lib, cases\nassert lib.top() == 1\nassert 'a' in cases.CASES\nprint('PASS all')\n");
        repo.Write("brief.md", "Update lib.top to return 2 and add 'zone' to CASES.\n");
        Directory.CreateDirectory(Path.Combine(repo.Root, ".vise"));
        File.WriteAllText(Path.Combine(repo.Root, ".vise", "vise.json"), new JsonObject
        {
            ["tests"] = new JsonObject
            {
                ["command"] = $"{python} test_all.py",
                ["results"] = new JsonObject
                {
                    ["format"] = "lines",
                    ["passPattern"] = "^PASS (?<name>.+)$",
                    ["failPattern"] = "^FAIL (?<name>.+)$",
                },
                ["files"] = new JsonArray("test_*.py"),
                ["baseCheck"] = false,
            },
            ["gates"] = new JsonArray("full-run", "review"),
            ["review"] = new JsonObject { ["provider"] = "scripted-review", ["rounds"] = 2, ["pack"] = false },
        }.ToJsonString());
        repo.Commit();
        var originalBase = repo.Git("rev-parse", "HEAD").Trim();

        // Step 1: Zone edits lib.py (top) and cases.py (adds 'zone'), then takes a snapshot, then reports done.
        // We simulate another zone merging into main right before the first run_tests call by running a quick
        // initial run (blocked) -> advancing main -> continuing with vise continue!
        using (var firstRun = new ScriptedModelServer(
        [
            ScriptedModelServer.ToolCall("e1", "edit", new JsonObject
            {
                ["path"] = "lib.py",
                ["old_string"] = "def top():\n    return 1",
                ["new_string"] = "def top():\n    return 2",
            }),
            ScriptedModelServer.ToolCall("e2", "edit", new JsonObject
            {
                ["path"] = "cases.py",
                ["old_string"] = "    'a',\n]",
                ["new_string"] = "    'a',\n    'zone',\n]",
            }),
            ScriptedModelServer.ToolCall("s1", "snapshot", new JsonObject { ["message"] = "Add zone case and bump top" }),
            ScriptedModelServer.Text("STATUS: blocked\nSUMMARY: Pausing before main moves."),
        ]))
        {
            WriteProviders(("author", firstRun.Url));
            Assert.Equal(1, await Vise(["run", "--zone", "z1", "--brief", Path.Combine(repo.Root, "brief.md"), "--provider", "author", "--workspace", repo.Root]));
        }

        // Step 2: Another zone lands on main, changing lib.py (bottom + new helper used by test_all.py) and cases.py (conflicting line 'other').
        repo.Write("lib.py", "def top():\n    return 1\n\n\ndef bottom():\n    return 99\n\n\ndef from_other_zone():\n    return 42\n");
        repo.Write("cases.py", "CASES = [\n    'a',\n    'other',\n]\n");
        repo.Write("test_all.py", "import lib, cases\nassert lib.bottom() == 99\nassert lib.from_other_zone() == 42\nassert 'other' in cases.CASES\nprint('PASS all')\n");
        repo.Commit();
        var movedMain = repo.Git("rev-parse", "HEAD").Trim();
        Assert.NotEqual(originalBase, movedMain);

        // Step 3: Continue zone z1. Startup merge cleans lib.py automatically and writes conflict markers into cases.py.
        // Agent inspects live cases.py via read from:"workspace", resolves cases.py keeping both 'other' and 'zone',
        // runs run_tests (passes on moved main!), and reports done -> full-run passes on first try, blind review sees only zone's diff.
        using var authorContinue = new ScriptedModelServer(
        [
            ScriptedModelServer.ToolCall("r_ws", "read", new JsonObject { ["path"] = "cases.py", ["from"] = "workspace" }),
            ScriptedModelServer.ToolCall("r_work", "read", new JsonObject { ["path"] = "cases.py" }),
            ScriptedModelServer.ToolCall("w1", "write", new JsonObject
            {
                ["path"] = "cases.py",
                ["content"] = "CASES = [\n    'a',\n    'other',\n    'zone',\n]\n",
                ["overwrite"] = true,
            }),
            ScriptedModelServer.ToolCall("t1", "run_tests", new JsonObject()),
            ScriptedModelServer.Text("STATUS: done\nSUMMARY: Resolved conflict and verified tests."),
        ]);
        using var reviewer = new ScriptedModelServer(
        [
            ScriptedModelServer.ToolCall("rv1", "read", new JsonObject { ["path"] = "lib.py" }),
            ScriptedModelServer.ToolCall("rv2", "read", new JsonObject { ["path"] = "cases.py" }),
            ScriptedModelServer.Text("""
                REVIEW: green

                SCENARIOS:
                S1: lib.top and cases | base: 1 | work: 2 and zone | right (lib.py:2)
                """),
        ]);
        WriteProviders(("author", authorContinue.Url), ("scripted-review", reviewer.Url));

        Assert.Equal(0, await Vise(["continue", "--zone", "z1", "--provider", "author", "--workspace", repo.Root]));

        // Verify agent saw workspace version through read from:"workspace" and saw conflict markers in working copy.
        var readWsResult = JsonNode.Parse(authorContinue.Requests[1])!["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>();
        Assert.Contains("cases.py [workspace]", readWsResult, StringComparison.Ordinal);
        Assert.Contains("'other'", readWsResult, StringComparison.Ordinal);
        Assert.DoesNotContain("'zone'", readWsResult, StringComparison.Ordinal);
        var readWorkResult = JsonNode.Parse(authorContinue.Requests[2])!["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>();
        Assert.Contains("<<<<<<< your changes", readWorkResult, StringComparison.Ordinal);
        Assert.Contains(">>>>>>> workspace", readWorkResult, StringComparison.Ordinal);

        // Verify reviewer diff contains ONLY zone z1's changes, NOT other zone's from_other_zone() or 'other'.
        var reviewTask = JsonNode.Parse(reviewer.Requests[0])!["messages"]![1]!["content"]!.GetValue<string>();
        Assert.Contains("+    return 2", reviewTask, StringComparison.Ordinal);
        Assert.Contains("+    'zone',", reviewTask, StringComparison.Ordinal);
        Assert.DoesNotContain("+def from_other_zone", reviewTask, StringComparison.Ordinal);
        Assert.DoesNotContain("+    'other',", reviewTask, StringComparison.Ordinal);

        // Verify session base moved forward to movedMain and publish creates a clean branch directly on movedMain.
        var info = SessionFile.Load(Path.Combine(repo.Root, ".vise", "sessions", "z1"));
        Assert.Equal(movedMain, info.BaseRevision);

        Assert.Equal(0, await Vise(["publish", "--zone", "z1", "--branch", "vise/z1", "--workspace", repo.Root]));
        Assert.Equal(movedMain, repo.Git("rev-parse", "vise/z1~1").Trim());
        var publishedDiff = repo.Git("diff", movedMain, "vise/z1");
        Assert.Contains("+    return 2", publishedDiff, StringComparison.Ordinal);
        Assert.Contains("+    'zone',", publishedDiff, StringComparison.Ordinal);
        Assert.DoesNotContain("+def from_other_zone", publishedDiff, StringComparison.Ordinal);
        Assert.DoesNotContain("+    'other',", publishedDiff, StringComparison.Ordinal);
    }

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
