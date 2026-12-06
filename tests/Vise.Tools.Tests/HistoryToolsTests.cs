using System.Text.Json.Nodes;
using Vise.TestSupport;
using Vise.Tools.History;
using Vise.Vcs.Git;
using Vise.Workspace;

namespace Vise.Tools.Tests;

public sealed class HistoryToolsTests : IDisposable
{
    private readonly GitRepo repo = new();

    public void Dispose() => repo.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Commit(string message)
    {
        repo.Git("add", "-A");
        repo.Git("commit", "-q", "-m", message);
        return repo.Git("rev-parse", "HEAD").Trim();
    }

    [Fact]
    public async Task Why_names_the_commit_of_each_run_of_lines_and_marks_the_work()
    {
        repo.Write("price.py", "RATE = 0.1\nLIMIT = 10\n");
        Commit("Add the bulk rate");
        repo.Write("price.py", "RATE = 0.1\nLIMIT = 9\n");
        var head = Commit("Lower the bulk limit for the sale\n\nThe sale runs until March.");
        File.WriteAllText(Path.Combine(repo.Root, "price.py"), "RATE = 0.1\nLIMIT = 9\nCAP = 100\n");
        var files = new DirectoryFiles(repo.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));

        var why = await new WhyTool(files, new GitVcs(repo.Root), head).InvokeAsync(new JsonObject { ["path"] = "price.py", ["start_line"] = 1, ["end_line"] = 3 }, Token);

        var lines = why.Content.TrimEnd().Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.EndsWith("Add the bulk rate", lines[0]);
        Assert.StartsWith($"2: {head[..10]}", lines[1]);
        Assert.EndsWith("Lower the bulk limit for the sale", lines[1]);
        Assert.Equal("3: not in the history yet (the work)", lines[2]);
    }

    [Fact]
    public async Task Log_search_and_commit_info_read_the_history()
    {
        repo.Write("a.txt", "a");
        Commit("Start");
        repo.Write("b.txt", "b");
        var head = Commit("Fix the bulk discount at ten items\n\nOrders of exactly ten paid full price.");
        var vcs = new GitVcs(repo.Root);

        var found = await new LogSearchTool(vcs, head).InvokeAsync(new JsonObject { ["pattern"] = "BULK" }, Token);
        var byPath = await new LogSearchTool(vcs, head).InvokeAsync(new JsonObject { ["path"] = "a.txt" }, Token);
        var info = await new CommitInfoTool(vcs).InvokeAsync(new JsonObject { ["revision"] = head }, Token);

        Assert.Contains("Fix the bulk discount at ten items", found.Content);
        Assert.DoesNotContain("Start", found.Content);
        Assert.Contains("Start", byPath.Content);
        Assert.Contains("Orders of exactly ten paid full price.", info.Content);
        Assert.Contains("A b.txt", info.Content);
        Assert.True((await new CommitInfoTool(vcs).InvokeAsync(new JsonObject { ["revision"] = "no-such" }, Token)).IsError);
    }
}
