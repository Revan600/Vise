using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Snapshots;
using Vise.Snapshots.Diff;
using Vise.Snapshots.Store;
using Vise.TestSupport;
using Vise.Tools.Edit;
using Vise.Tools.Work;
using Vise.Vcs.Git;
using Vise.Workspace;

namespace Vise.Integration.Tests;

/// <summary>An implement run without a model: a layer over the live repository, edits by tools, snapshots, a published branch.</summary>
public sealed class ImplementToBranchTests : IDisposable
{
    private readonly GitRepo repo = new();
    private readonly string state = Directory.CreateTempSubdirectory("vise-state-").FullName;

    public void Dispose()
    {
        repo.Dispose();
        Directory.Delete(state, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Edits_become_a_branch_whose_git_diff_matches_ours_and_the_repository_stays_untouched()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "src"));
        repo.Write("src/Prices.cs", "class Prices\n{\n    int Total(int a, int b) => a + b;\n}\n");
        repo.Write("README.md", "Prices\n");
        repo.Write("obsolete.txt", "remove me\n");
        repo.Commit();

        var vcs = new GitVcs(repo.Root);
        var baseRevision = await vcs.ResolveAsync("HEAD", Token);
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        var snapshots = new SnapshotStore(Path.Combine(state, "snapshots"), TimeProvider.System);
        var overlay = new OverlayFiles(repo.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden), Path.Combine(state, "overlay"), objects);
        var session = new WorkSession(overlay, objects, snapshots, [new TextDiffHandler(), new BinaryDiffHandler()]);
        session.EnsureBase();

        await Call(new EditTool(overlay), new JsonObject { ["path"] = "src/Prices.cs", ["old_string"] = "a + b", ["new_string"] = "a * b" });
        await Call(new SnapshotTool(session), new JsonObject { ["message"] = "Multiply in Total" });
        await Call(new WriteTool(overlay), new JsonObject { ["path"] = "src/Tax.cs", ["content"] = "class Tax { }\n" });
        await Call(new DeleteTool(overlay), new JsonObject { ["path"] = "obsolete.txt" });
        await Call(new SnapshotTool(session), new JsonObject { ["message"] = "Add Tax, drop obsolete file" });
        var ourDiff = session.Diff();

        Assert.Equal("", repo.Git("status", "--porcelain"));

        await vcs.PublishBranchAsync(baseRevision, "vise/work", new SnapshotPublisher(snapshots, objects, overlay.BaseHashes).Commits(), Token);

        Assert.Equal(["Add Tax, drop obsolete file", "Multiply in Total", "base"], repo.Git("log", "--format=%s", "vise/work").Trim().Split('\n'));
        Assert.Equal(
            repo.Git("diff", "--numstat", baseRevision, "vise/work").Trim(),
            repo.Run(ourDiff, "apply", "--numstat", "-").Trim());
        repo.Git("checkout", "-q", "vise/work");
        foreach (var path in new[] { "src/Prices.cs", "src/Tax.cs", "README.md" })
        {
            Assert.Equal(System.Text.Encoding.UTF8.GetString(overlay.Read(path)), repo.Read(path));
        }

        Assert.False(File.Exists(Path.Combine(repo.Root, "obsolete.txt")));
    }

    private static async Task Call(ITool tool, JsonObject input)
    {
        var outcome = await tool.InvokeAsync(input, Token);
        Assert.False(outcome.IsError, outcome.Content);
    }
}
