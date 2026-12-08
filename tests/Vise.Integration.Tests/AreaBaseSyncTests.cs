using Vise.Abstractions.Env;
using Vise.Abstractions.Vcs;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Env.Local;
using Vise.TestSupport;
using Vise.Vcs.Git;
using Vise.Workspace;

namespace Vise.Integration.Tests;

public sealed class AreaBaseSyncTests : IDisposable
{
    private readonly GitRepo workspace = new();
    private readonly string area;
    private readonly string state = Directory.CreateTempSubdirectory("vise-area-state-").FullName;

    public AreaBaseSyncTests()
    {
        workspace.Write(".gitignore", "out/\n");
        workspace.Write("a.txt", "a1");
        workspace.Write("b.txt", "b1");
        workspace.Write("c.txt", "c1");
        workspace.Commit();
        area = Path.Combine(state, "area");
        workspace.Git("worktree", "add", "-q", "--detach", area, "HEAD");
        Directory.CreateDirectory(Path.Combine(area, "out"));
        File.WriteAllText(Path.Combine(area, "out", "build.bin"), "built");
    }

    public void Dispose()
    {
        workspace.Dispose();
        TempWorkspace.DeleteTree(state);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string AreaFile(string path) => File.ReadAllText(Path.Combine(area, path));

    private byte[]? Live(string path) => File.Exists(Path.Combine(workspace.Root, path)) ? File.ReadAllBytes(Path.Combine(workspace.Root, path)) : null;

    private AreaBaseSync Sync(string? root = null, IVcs? project = null) =>
        new(new LocalAreaFiles(root ?? area), project ?? new GitVcs(workspace.Root), () => ProjectCheckout(root ?? area), Live, Path.Combine(state, "base.txt"));

    private static GitVcs? ProjectCheckout(string root) => File.Exists(Path.Combine(root, ".git")) || Directory.Exists(Path.Combine(root, ".git")) ? new GitVcs(root) : null;

    [Fact]
    public async Task An_area_behind_the_workspace_gets_its_commits_and_local_changes_and_keeps_its_build_output()
    {
        workspace.Write("a.txt", "a2");
        File.Delete(Path.Combine(workspace.Root, "b.txt"));
        workspace.Write("d.txt", "d2");
        workspace.Commit();
        workspace.Write("c.txt", "c-local");
        workspace.Write("e.txt", "untracked");

        var note = await Sync().SyncAsync(Token);

        Assert.Equal(("a2", "c-local", "d2", "built"), (AreaFile("a.txt"), AreaFile("c.txt"), AreaFile("d.txt"), AreaFile("out/build.bin")));
        Assert.False(File.Exists(Path.Combine(area, "b.txt")));
        Assert.False(File.Exists(Path.Combine(area, "e.txt")));
        Assert.Contains("3 written, 1 deleted", note);
    }

    [Fact]
    public async Task The_next_build_takes_new_commits_puts_back_a_local_change_the_workspace_dropped_and_says_nothing_when_level()
    {
        workspace.Write("c.txt", "c-local");
        await Sync().SyncAsync(Token);
        workspace.Git("checkout", "--", "c.txt");
        workspace.Write("a.txt", "a3");
        workspace.Commit();

        var second = await Sync().SyncAsync(Token);
        var third = await Sync().SyncAsync(Token);

        Assert.Equal(("a3", "c1"), (AreaFile("a.txt"), AreaFile("c.txt")));
        Assert.Contains("2 written, 0 deleted", second);
        Assert.Null(third);
    }

    [Fact]
    public async Task An_area_whose_checkout_moved_is_compared_from_its_own_head_again()
    {
        workspace.Write("a.txt", "a2");
        workspace.Commit();
        await Sync().SyncAsync(Token);
        workspace.Write("b.txt", "b3");
        workspace.Commit();
        // Someone moves the area's checkout by hand to the newest commit and edits a tracked file there.
        new GitRepoAt(area).Git("checkout", "-q", "-f", "--detach", workspace.Git("rev-parse", "HEAD").Trim());
        File.WriteAllText(Path.Combine(area, "c.txt"), "edited in the area");

        var note = await Sync().SyncAsync(Token);

        Assert.Equal(("a2", "b3", "c1"), (AreaFile("a.txt"), AreaFile("b.txt"), AreaFile("c.txt")));
        Assert.Contains("1 written, 0 deleted", note);
    }

    [Fact]
    public async Task A_revision_the_workspace_no_longer_has_starts_the_comparison_over_from_the_areas_head()
    {
        var areaHead = workspace.Git("rev-parse", "HEAD").Trim();
        File.WriteAllText(Path.Combine(state, "base.txt"), $"{new string('0', 40)}\n{areaHead}\n");
        workspace.Write("a.txt", "a2");
        workspace.Commit();

        var note = await Sync().SyncAsync(Token);

        Assert.Equal("a2", AreaFile("a.txt"));
        Assert.Contains("1 written, 0 deleted", note);
    }

    [Fact]
    public async Task A_sync_cut_short_leaves_no_record_so_the_next_one_finds_what_it_wrote()
    {
        var first = workspace.Git("rev-parse", "HEAD").Trim();
        await Sync().SyncAsync(Token);
        workspace.Write("a.txt", "a2");
        workspace.Write("z.txt", "z2");
        workspace.Commit();
        // A folder where the base has a file: a.txt is written, then z.txt cannot be.
        Directory.CreateDirectory(Path.Combine(area, "z.txt"));
        File.WriteAllText(Path.Combine(area, "z.txt", "inside"), "x");

        await Assert.ThrowsAnyAsync<Exception>(() => Sync().SyncAsync(Token));
        TempWorkspace.DeleteTree(Path.Combine(area, "z.txt"));
        workspace.Git("reset", "-q", "--hard", first);
        await Sync().SyncAsync(Token);

        Assert.Equal("a1", AreaFile("a.txt"));
        Assert.False(File.Exists(Path.Combine(area, "z.txt")));
    }

    [Fact]
    public async Task A_tracked_file_a_build_rewrote_is_put_back_before_the_next_build()
    {
        var python = LocalPython.Require(Assert.Skip);
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        var build = new BuildArea(new LocalAreaFiles(area), new FileLock(Path.Combine(state, "lock")), new AppliedChanges(Path.Combine(state, "journal.json"), objects), objects);
        var sources = new SourceWatch(new WorkingCopyTracker(area, WorkspacePaths.DefaultHidden, Path.Combine(state, "sources.bin")), new GitVcs(area).IgnoredAsync);
        var environment = new LocalEnvironment("local", [new LocalArea(build, sources, Sync())], new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"), _ => { });
        Task<EnvironmentRun> Run(string code) => environment.RunAsync(new Dictionary<string, byte[]?>(),
            [new CommandSpec($"{python} -c \"{code}\"", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1))], Path.Combine(state, "results"), Token);

        var rewrote = await Run("open('a.txt','w').write('built')");
        Assert.Equal("built", AreaFile("a.txt"));
        await Run("pass");

        Assert.Contains("a.txt", rewrote.Written.Keys);
        Assert.Equal("a1", AreaFile("a.txt"));
    }

    [Fact]
    public async Task A_folder_the_base_turned_into_a_file_and_a_file_turned_into_a_folder_both_follow()
    {
        Directory.CreateDirectory(Path.Combine(workspace.Root, "foo"));
        workspace.Write("foo/bar.txt", "bar");
        workspace.Commit();
        await Sync().SyncAsync(Token);
        File.Delete(Path.Combine(workspace.Root, "foo", "bar.txt"));
        Directory.Delete(Path.Combine(workspace.Root, "foo"));
        workspace.Write("foo", "now a file");
        File.Delete(Path.Combine(workspace.Root, "c.txt"));
        Directory.CreateDirectory(Path.Combine(workspace.Root, "c.txt"));
        workspace.Write("c.txt/inner.txt", "now a folder");
        workspace.Commit();

        var note = await Sync().SyncAsync(Token);

        Assert.Equal(("now a file", "now a folder"), (AreaFile("foo"), AreaFile("c.txt/inner.txt")));
        Assert.Contains("2 written, 2 deleted", note);
    }

    [Fact]
    public async Task A_folder_that_is_no_checkout_is_built_as_it_is_and_said_so_once()
    {
        var plain = Directory.CreateDirectory(Path.Combine(state, "plain")).FullName;
        var sync = Sync(plain);

        var first = await sync.SyncAsync(Token);
        var second = await sync.SyncAsync(Token);

        Assert.Contains("is not a checkout", first);
        Assert.Null(second);
    }

    [Fact]
    public async Task A_build_whose_area_cannot_be_brought_to_the_base_fails_with_the_reason_and_runs_nothing()
    {
        var notARepository = Directory.CreateDirectory(Path.Combine(state, "nowhere")).FullName;
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        var files = new LocalAreaFiles(area);
        var build = new BuildArea(files, new FileLock(Path.Combine(state, "lock")), new AppliedChanges(Path.Combine(state, "journal.json"), objects), objects);
        var environment = new LocalEnvironment("local", [new LocalArea(build, Base: Sync(project: new GitVcs(notARepository)))],
            new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"), _ => { });

        var run = await environment.RunAsync(new Dictionary<string, byte[]?>(), [new CommandSpec("git --version", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1))],
            Path.Combine(state, "results"), Token);

        var result = Assert.Single(run.Commands);
        Assert.Equal("bring the build area to the base", result.Command);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("could not bring build area", File.ReadAllText(result.LogPath));
    }

    // git in another folder than the repository the test made.
    private sealed class GitRepoAt(string root)
    {
        public string Git(params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            using var process = System.Diagnostics.Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
        }
    }
}
