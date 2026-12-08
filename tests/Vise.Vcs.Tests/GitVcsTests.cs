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

    [Theory]
    [InlineData("--output=written.txt")]
    [InlineData("-p")]
    [InlineData("")]
    public async Task A_revision_that_reads_as_an_option_is_refused_and_writes_nothing(string revision)
    {
        repo.Write("a.txt", "a");
        repo.Commit();
        var vcs = new GitVcs(repo.Root);

        await Assert.ThrowsAsync<VcsException>(() => vcs.CommitAsync(revision, Token));
        await Assert.ThrowsAsync<VcsException>(() => vcs.LogAsync(revision, null, null, null, 5, Token));
        await Assert.ThrowsAsync<VcsException>(() => vcs.BranchesWithAsync(revision, Token));
        Assert.False(File.Exists(Path.Combine(repo.Root, "written.txt")));
    }

    [Fact]
    public async Task Ignored_paths_follow_the_ignore_rules_whether_they_exist_or_not()
    {
        repo.Write(".gitignore", "__pycache__/\n*.log\n");
        repo.Write("kept.log", "tracked anyway");
        repo.Git("add", "-f", "kept.log");
        repo.Commit();
        var vcs = new GitVcs(repo.Root);

        var ignored = await vcs.IgnoredAsync(["src/__pycache__/a.pyc", "kept.log", "build.log", "src/a.py"], Token);
        var none = await vcs.IgnoredAsync(["src/a.py"], Token);

        Assert.Equal(["build.log", "kept.log", "src/__pycache__/a.pyc"], ignored.Order(StringComparer.Ordinal));
        Assert.Empty(none);
    }

    [Fact]
    public async Task A_large_input_and_output_at_once_do_not_block_git()
    {
        var text = string.Concat(Enumerable.Range(0, 40_000).Select(n => $"line {n} of a file larger than any pipe buffer\n"));
        repo.Write("big.txt", text);
        repo.Commit();
        var head = repo.Git("rev-parse", "HEAD").Trim();

        var blame = await new GitVcs(repo.Root).BlameAsync(head, "big.txt", System.Text.Encoding.UTF8.GetBytes(text), 1, 40_000, Token);

        Assert.Equal(40_000, blame.Count);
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
    public async Task Local_changes_name_paths_with_spaces_and_letters_beyond_ascii_and_both_sides_of_a_rename()
    {
        repo.Write("цена с пробелом.txt", "x\n");
        repo.Commit();
        repo.Write("цена с пробелом.txt", "y\n");
        repo.Git("mv", "keep.txt", "kept.txt");

        var changes = await new GitVcs(repo.Root).LocalChangesAsync(Token);

        Assert.Equal(["keep.txt", "kept.txt", "цена с пробелом.txt"], changes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Changes_between_revisions_come_with_their_content_and_leave_a_submodule_out()
    {
        var vcs = new GitVcs(repo.Root);
        var before = await vcs.ResolveAsync("HEAD", Token);
        repo.Write("src/a.txt", "A\n");
        repo.Write("new file.txt", "new\n");
        File.Delete(Path.Combine(repo.Root, "old.txt"));
        repo.Git("add", "-A");
        // A submodule entry: a commit of another repository at sub/.
        repo.Git("update-index", "--add", "--cacheinfo", $"160000,{before},sub");
        repo.Git("commit", "-q", "-m", "change");

        var changes = await vcs.ChangesAsync(before, "HEAD", Token);

        Assert.Equal(["new file.txt", "old.txt", "src/a.txt"], changes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(changes.Keys.Order(StringComparer.Ordinal), (await vcs.ChangedPathsAsync(before, "HEAD", Token)).Order(StringComparer.Ordinal));
        Assert.Equal("A\n", Encoding.UTF8.GetString(changes["src/a.txt"]!));
        Assert.Equal("new\n", Encoding.UTF8.GetString(changes["new file.txt"]!));
        Assert.Null(changes["old.txt"]);
    }

    [Fact]
    public async Task A_removed_submodule_is_no_deleted_file()
    {
        var vcs = new GitVcs(repo.Root);
        var head = await vcs.ResolveAsync("HEAD", Token);
        repo.Git("update-index", "--add", "--cacheinfo", $"160000,{head},sub");
        repo.Git("commit", "-q", "-m", "add sub");
        var with = await vcs.ResolveAsync("HEAD", Token);
        repo.Git("rm", "-q", "--cached", "sub");
        repo.Git("commit", "-q", "-m", "drop sub");

        var changes = await vcs.ChangesAsync(with, "HEAD", Token);

        Assert.Empty(changes);
        Assert.Empty(await vcs.ChangedPathsAsync(with, "HEAD", Token));
    }

    [Fact]
    public async Task A_merge_commit_lists_what_it_brought_against_its_first_parent()
    {
        repo.Git("checkout", "-q", "-b", "side");
        repo.Write("side.txt", "s\n");
        repo.Commit();
        repo.Git("checkout", "-q", "-");
        repo.Write("main.txt", "m\n");
        repo.Commit();
        repo.Git("merge", "-q", "--no-edit", "side");

        var merge = await new GitVcs(repo.Root).CommitAsync("HEAD", Token);

        Assert.Equal(["A side.txt +1 -0"], merge.Files);
    }

    [Fact]
    public async Task A_commit_file_comes_from_both_sides_of_a_rename_and_is_null_where_one_side_lacks_it()
    {
        var lines = string.Concat(Enumerable.Range(1, 10).Select(i => $"rate {i}\n"));
        repo.Write("moved.txt", lines);
        repo.Commit();
        repo.Git("mv", "moved.txt", "renamed.txt");
        repo.Write("renamed.txt", lines.Replace("rate 5\n", "rate 50\n", StringComparison.Ordinal));
        repo.Write("added.txt", "new\n");
        File.Delete(Path.Combine(repo.Root, "keep.txt"));
        repo.Commit();
        var vcs = new GitVcs(repo.Root);
        var root = repo.Git("rev-list", "--max-parents=0", "HEAD").Trim();

        var renamed = await vcs.CommitFileAsync("HEAD", "renamed.txt", Token);
        var added = await vcs.CommitFileAsync("HEAD", "added.txt", Token);
        var deleted = await vcs.CommitFileAsync("HEAD", "keep.txt", Token);
        var first = await vcs.CommitFileAsync(root, "src/a.txt", Token);

        Assert.Equal(lines, Encoding.UTF8.GetString(renamed!.Before!));
        Assert.Contains("rate 50\n", Encoding.UTF8.GetString(renamed.After!), StringComparison.Ordinal);
        Assert.Null(added!.Before);
        Assert.Equal("new\n", Encoding.UTF8.GetString(added.After!));
        Assert.Equal("keep\n", Encoding.UTF8.GetString(deleted!.Before!));
        Assert.Null(deleted.After);
        Assert.Null(first!.Before);
        Assert.Equal("a\n", Encoding.UTF8.GetString(first.After!));
        Assert.Null(await vcs.CommitFileAsync("HEAD", "src/a.txt", Token));
        await Assert.ThrowsAsync<VcsException>(() => vcs.CommitFileAsync("HEAD", "a\nb", Token));
    }

    [Fact]
    public async Task A_renamed_file_is_found_by_its_old_path_too()
    {
        var lines = string.Concat(Enumerable.Range(1, 10).Select(i => $"rate {i}\n"));
        repo.Write("moved.txt", lines);
        repo.Commit();
        repo.Git("mv", "moved.txt", "renamed.txt");
        repo.Commit();
        var vcs = new GitVcs(repo.Root);

        var byOld = await vcs.CommitFileAsync("HEAD", "moved.txt", Token);
        var byNew = await vcs.CommitFileAsync("HEAD", "renamed.txt", Token);

        Assert.Equal(lines, Encoding.UTF8.GetString(byOld!.Before!));
        Assert.Equal(lines, Encoding.UTF8.GetString(byOld.After!));
        Assert.Equal(byNew!.After, byOld.After);
        Assert.Null(await vcs.CommitFileAsync("HEAD~1", "renamed.txt", Token));
    }

    [Fact]
    public async Task Ignore_starts_a_new_line_after_a_last_line_without_one()
    {
        var folder = Path.Combine(repo.Root, ".vise");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "cache/");

        await new GitVcs(repo.Root).IgnoreAsync(folder, ["sessions/"], Token);

        Assert.Equal(["cache/", "sessions/"], File.ReadAllLines(Path.Combine(folder, ".gitignore")));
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

    [Fact]
    public async Task Ignored_entries_lists_untracked_ignored_folders_and_files_only()
    {
        Directory.CreateDirectory(Path.Combine(repo.Root, "src"));
        Directory.CreateDirectory(Path.Combine(repo.Root, "Build"));
        repo.Write(".gitignore", "/Build/\n*.log\n");
        repo.Write("src/app.cpp", "int main() {}");
        repo.Commit();
        repo.Write("Build/app.pdb", "pdb");
        repo.Write("Build/gen.cpp", "int gen() {}");
        repo.Write("notes.log", "log");
        repo.Write("src/new.cpp", "int n() {}");

        var ignored = await new GitVcs(repo.Root).IgnoredEntriesAsync(Token);

        Assert.Contains("Build/", ignored);
        Assert.Contains("notes.log", ignored);
        Assert.DoesNotContain("src/app.cpp", ignored);
        Assert.DoesNotContain("src/new.cpp", ignored);
        Assert.DoesNotContain("Build/app.pdb", ignored);
    }
}
