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

        var lines = why.Content.Split('\n');
        Assert.EndsWith("Add the bulk rate", lines[0]);
        Assert.StartsWith($"2: {head[..10]}", lines[1]);
        Assert.EndsWith("Lower the bulk limit for the sale", lines[1]);
        Assert.Equal("3: not in the history yet (the work)", lines[2]);
        Assert.EndsWith($"\n{head[..10]}:\n  Lower the bulk limit for the sale\n  \n  The sale runs until March.\n", why.Content);
        Assert.DoesNotContain("  Add the bulk rate", why.Content);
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
        var info = await new CommitInfoTool(vcs, head).InvokeAsync(new JsonObject { ["revision"] = head }, Token);

        Assert.Contains("Fix the bulk discount at ten items", found.Content);
        Assert.DoesNotContain("Start", found.Content);
        Assert.Contains("Start", byPath.Content);
        Assert.Contains("Orders of exactly ten paid full price.", info.Content);
        Assert.Contains("A b.txt +1 -0", info.Content);
        Assert.DoesNotContain("Latest", info.Content);
        Assert.True((await new CommitInfoTool(vcs, head).InvokeAsync(new JsonObject { ["revision"] = "no-such" }, Token)).IsError);
    }

    [Fact]
    public async Task Log_search_by_text_finds_the_commits_that_added_or_removed_it()
    {
        repo.Write("a.txt", "rate = 1\n");
        Commit("Add the rate");
        repo.Write("a.txt", "rate = 1\nlimit = 2\n");
        Commit("Add the limit");
        repo.Write("a.txt", "limit = 2\n");
        var head = Commit("Drop the rate");

        var found = await new LogSearchTool(new GitVcs(repo.Root), head).InvokeAsync(new JsonObject { ["text"] = "rate = 1" }, Token);

        var subjects = found.Content.TrimEnd().Split('\n').Select(l => l[(l.IndexOf(": ", StringComparison.Ordinal) + 2)..]);
        Assert.Equal(["Drop the rate", "Add the rate"], subjects);
    }

    [Fact]
    public async Task Commit_info_of_the_base_or_a_branch_lists_its_latest_commits_and_branches()
    {
        repo.Write("a.txt", "a");
        Commit("First");
        repo.Write("a.txt", "b");
        var head = Commit("Second");
        repo.Git("branch", "feature");
        var vcs = new GitVcs(repo.Root);

        var byBase = await new CommitInfoTool(vcs, head).InvokeAsync(new JsonObject { ["revision"] = "base" }, Token);
        var byBranch = await new CommitInfoTool(vcs, head).InvokeAsync(new JsonObject { ["commit"] = "feature" }, Token);

        Assert.StartsWith($"{head} ", byBase.Content);
        Assert.Contains("Branches: ", byBase.Content);
        Assert.Contains("feature", byBase.Content);
        Assert.Contains("M a.txt +1 -1", byBase.Content);
        Assert.Contains("Latest 2 commits of base:\n", byBase.Content);
        Assert.EndsWith(": First\n", byBase.Content);
        Assert.Contains("Latest 2 commits of feature:\n", byBranch.Content);
    }

    [Fact]
    public async Task A_backward_range_is_an_error_and_a_path_is_taken_as_the_history_names_it()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "src"));
        repo.Write("src/a.txt", "one\ntwo\n");
        var head = Commit("Add a");
        var files = new DirectoryFiles(repo.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden));
        var vcs = new GitVcs(repo.Root);

        var backward = await new WhyTool(files, vcs, head).InvokeAsync(new JsonObject { ["path"] = "src/a.txt", ["start_line"] = 2, ["end_line"] = 1 }, Token);
        var dotted = await new LogSearchTool(vcs, head).InvokeAsync(new JsonObject { ["path"] = @".\src\a.txt" }, Token);

        Assert.True(backward.IsError);
        Assert.Contains("Add a", dotted.Content);
    }
}
