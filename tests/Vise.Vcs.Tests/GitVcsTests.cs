using System.Text;
using Vise.Abstractions.Vcs;
using Vise.TestSupport;
using Vise.Vcs.Git;

namespace Vise.Vcs.Tests;

public sealed class GitVcsTests : IDisposable
{
    private readonly GitRepo repo = new();
    private readonly string target = Directory.CreateTempSubdirectory("vise-materialized-").FullName;

    public GitVcsTests()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "src"));
        repo.Write("src/a.txt", "a\n");
        repo.Write("keep.txt", "keep\n");
        repo.Write("old.txt", "old\n");
        repo.Commit();
    }

    public void Dispose()
    {
        repo.Dispose();
        Directory.Delete(target, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Resolve_gives_the_commit_of_a_reference()
    {
        var head = repo.Git("rev-parse", "HEAD").Trim();

        Assert.Equal(head, await new GitVcs(repo.Root).ResolveAsync("HEAD", Token));
    }

    [Fact]
    public async Task Resolve_of_an_unknown_reference_fails() =>
        await Assert.ThrowsAsync<VcsException>(() => new GitVcs(repo.Root).ResolveAsync("no-such-branch", Token));

    [Fact]
    public async Task Materialize_writes_the_files_of_the_revision()
    {
        await new GitVcs(repo.Root).MaterializeAsync("HEAD", target, Token);

        Assert.Equal("a\n", File.ReadAllText(Path.Combine(target, "src", "a.txt")));
        Assert.Equal(["keep.txt", "old.txt", "src"], Directory.EnumerateFileSystemEntries(target).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Publish_makes_one_commit_per_entry_without_touching_the_working_tree()
    {
        var vcs = new GitVcs(repo.Root);
        var baseRevision = await vcs.ResolveAsync("HEAD", Token);
        repo.Write("keep.txt", "local edit, not ours\n");

        var head = await vcs.PublishBranchAsync(baseRevision, "work", [
            new PublishedCommit("Change a", new Dictionary<string, byte[]?> { ["src/a.txt"] = Encoding.UTF8.GetBytes("A\n") }),
            new PublishedCommit("Add b, drop old", new Dictionary<string, byte[]?> { ["src/b.txt"] = Encoding.UTF8.GetBytes("b\n"), ["old.txt"] = null }),
        ], Token);

        Assert.Equal(head, repo.Git("rev-parse", "work").Trim());
        Assert.Equal(["Add b, drop old", "Change a", "base"], repo.Git("log", "--format=%s", "work").Trim().Split('\n'));
        Assert.Equal("A\n", repo.Git("show", "work:src/a.txt"));
        Assert.Equal("keep.txt\nsrc/a.txt\nsrc/b.txt", repo.Git("ls-tree", "-r", "--name-only", "work").Trim());
        Assert.Equal("local edit, not ours\n", repo.Read("keep.txt"));
        Assert.Contains("keep.txt", repo.Git("status", "--porcelain"));
    }

    [Fact]
    public async Task Publish_refuses_to_overwrite_an_existing_branch()
    {
        var vcs = new GitVcs(repo.Root);
        var baseRevision = await vcs.ResolveAsync("HEAD", Token);
        repo.Git("branch", "taken");

        await Assert.ThrowsAsync<VcsException>(() => vcs.PublishBranchAsync(baseRevision, "taken", [], Token));
    }

    [Fact]
    public async Task Ignore_adds_only_missing_patterns()
    {
        var vcs = new GitVcs(repo.Root);
        var folder = Path.Combine(repo.Root, ".vise");

        await vcs.IgnoreAsync(folder, ["cache/", "sessions/"], Token);
        await vcs.IgnoreAsync(folder, ["sessions/", "local.json"], Token);

        Assert.Equal(["cache/", "sessions/", "local.json"], File.ReadAllLines(Path.Combine(folder, ".gitignore")));
    }
}
