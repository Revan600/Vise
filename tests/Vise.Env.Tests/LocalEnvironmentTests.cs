using System.Text;
using Vise.Abstractions.Env;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Env.Local;
using Vise.TestSupport;
using Vise.Workspace;

namespace Vise.Env.Tests;

public sealed class LocalEnvironmentTests : IDisposable
{
    private readonly TempWorkspace area = new();
    private readonly string state = Directory.CreateTempSubdirectory("vise-local-env-").FullName;

    public void Dispose()
    {
        area.Dispose();
        Directory.Delete(state, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LocalEnvironment Environment(
        List<string> notes, bool watch = true, Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlySet<string>>>? ignored = null,
        Func<string, bool>? excluded = null)
    {
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        var buildArea = new BuildArea(new LocalAreaFiles(area.Root), new FileLock(Path.Combine(state, "lock")), new AppliedChanges(Path.Combine(state, "journal.json"), objects), objects);
        var sources = watch ? new SourceWatch(new WorkingCopyTracker(area.Root, WorkspacePaths.DefaultHidden, Path.Combine(state, "sources.bin")), ignored, excluded) : null;
        return new LocalEnvironment("local", buildArea, new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"), notes.Add, sources);
    }

    private static CommandSpec Python(string code) => new($"{LocalPython.Require(Assert.Skip)} -c \"{code}\"", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    [Fact]
    public async Task Build_output_the_version_control_ignores_the_project_excludes_or_binaries_stay_out_of_the_work()
    {
        area.With("src/a.py", "x = 1").With("src/__pycache__/b.pyc", "\0from an earlier run");
        var notes = new List<string>();
        Task<IReadOnlySet<string>> Ignored(IReadOnlyList<string> paths, CancellationToken token) =>
            Task.FromResult<IReadOnlySet<string>>(paths.Where(p => p.StartsWith(".pytest_cache/", StringComparison.Ordinal)).ToHashSet());

        var run = await Environment(notes, ignored: Ignored, excluded: p => p.StartsWith("reports/", StringComparison.Ordinal)).RunAsync(
            new Dictionary<string, byte[]?>(),
            [Python("import os; [os.makedirs(d, exist_ok=True) for d in ('src/__pycache__', '.pytest_cache', 'reports', 'gen')]; "
                + "open('src/__pycache__/a.pyc','wb').write(bytes([0,1,2,3])); open('src/__pycache__/b.pyc','wb').write(bytes([0,9])); open('.pytest_cache/v','w').write('1'); "
                + "open('reports/r.txt','w').write('r'); open('gen/made.py','w').write('y = 2')")],
            Path.Combine(state, "results"), Token);

        Assert.Equal(["gen/made.py"], run.Written.Keys);
        Assert.Contains(notes, n => n.Contains("4 file(s) the work leaves out", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(area.Root, "gen/made.py")));
        Assert.False(File.Exists(Path.Combine(area.Root, "src/__pycache__/a.pyc")));
        Assert.False(File.Exists(Path.Combine(area.Root, "reports/r.txt")));
        Assert.True(File.Exists(Path.Combine(area.Root, ".pytest_cache/v")));
        Assert.True(File.Exists(Path.Combine(area.Root, "src/__pycache__/b.pyc")));
    }

    [Fact]
    public async Task Files_a_stopped_build_made_are_removed_from_the_area()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var made = Path.Combine(area.Root, "gen", "made.py");
        var command = Python("import os, time; os.makedirs('gen', exist_ok=True); open('gen/made.py','w').write('y'); time.sleep(60)");
        var running = Environment([]).RunAsync(new Dictionary<string, byte[]?>(), [command], Path.Combine(state, "results"), stop.Token);
        for (var i = 0; i < 200 && !File.Exists(made); i++)
        {
            await Task.Delay(50, Token);
        }

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.False(File.Exists(made));
    }

    [Fact]
    public async Task Source_files_a_build_writes_come_back_and_new_ones_leave_the_area()
    {
        area.With("proto.def", "v1").With("gen/messages.cs", "old").With("obj/cache.bin", "x");
        var notes = new List<string>();
        var changes = new Dictionary<string, byte[]?> { ["proto.def"] = "v2"u8.ToArray() };

        var run = await Environment(notes).RunAsync(changes,
            [Python("open('gen/messages.cs','w').write('new'); open('gen/extra.cs','w').write('added'); open('obj/cache.bin','w').write('y')")],
            Path.Combine(state, "results"), Token);

        Assert.True(Assert.Single(run.Commands).Succeeded, run.Commands[0].Tail);
        Assert.Equal(["gen/extra.cs", "gen/messages.cs"], run.Written.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("new", Encoding.UTF8.GetString(run.Written["gen/messages.cs"]!));
        Assert.False(File.Exists(Path.Combine(area.Root, "gen/extra.cs")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(area.Root, "proto.def")));
        Assert.Contains(notes, n => n.Contains("gen/messages.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_only_file_the_build_made_leaves_with_the_folders_made_for_it()
    {
        area.With("src/a.py", "x = 1");

        await Environment([]).RunAsync(new Dictionary<string, byte[]?>(),
            [Python("import os, stat; os.makedirs('gen/deep'); open('gen/deep/made.py','w').write('y'); os.chmod('gen/deep/made.py', stat.S_IREAD)")],
            Path.Combine(state, "results"), Token);

        Assert.False(Directory.Exists(Path.Combine(area.Root, "gen")));
        Assert.True(File.Exists(Path.Combine(area.Root, "src/a.py")));
    }

    [Fact]
    public async Task Without_the_ignore_rules_nothing_is_taken_or_removed_and_the_note_says_why()
    {
        var notes = new List<string>();
        static Task<IReadOnlySet<string>> Broken(IReadOnlyList<string> paths, CancellationToken token) =>
            throw new Vise.Abstractions.Vcs.VcsException("git check-ignore failed: fatal: outside repository");

        var run = await Environment(notes, ignored: Broken).RunAsync(new Dictionary<string, byte[]?>(),
            [Python("open('made.py','w').write('x')")], Path.Combine(state, "results"), Token);

        Assert.Empty(run.Written);
        Assert.True(File.Exists(Path.Combine(area.Root, "made.py")));
        Assert.Contains(notes, n => n.Contains("could not say which it ignores (git check-ignore failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_watching_nothing_is_reported()
    {
        var run = await Environment([], watch: false).RunAsync(new Dictionary<string, byte[]?>(),
            [Python("open('made.cs','w').write('x')")], Path.Combine(state, "results"), Token);

        Assert.Empty(run.Written);
    }

    // Two build areas of one environment, each with its own lock and journal; a run appends to ran.txt in the one it took.
    private (LocalEnvironment Pool, string[] Roots, string[] Locks) Pool(List<string> notes, TempWorkspace second, string? lastAreaFile = null)
    {
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        string[] roots = [area.Root, second.Root];
        string[] locks = [Path.Combine(state, "a", "lock"), Path.Combine(state, "b", "lock")];
        var areas = roots.Select((root, i) => new LocalArea(new BuildArea(new LocalAreaFiles(root), new FileLock(locks[i]),
            new AppliedChanges(Path.Combine(Path.GetDirectoryName(locks[i])!, "journal.json"), objects), objects))).ToList();
        return (new LocalEnvironment("pool", areas, new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"), notes.Add, lastAreaFile), roots, locks);
    }

    private static int Runs(string root) => File.Exists(Path.Combine(root, "ran.txt")) ? File.ReadAllText(Path.Combine(root, "ran.txt")).Length : 0;

    private Task<EnvironmentRun> Mark(LocalEnvironment pool) =>
        pool.RunAsync(new Dictionary<string, byte[]?>(), [Python("open('ran.txt','a').write('x')")], Path.Combine(state, "results"), Token);

    [Fact]
    public async Task A_build_takes_a_free_area_of_the_pool_and_keeps_to_it_while_it_is_free()
    {
        using var second = new TempWorkspace();
        var notes = new List<string>();
        var (pool, roots, locks) = Pool(notes, second);

        using (new FileLock(locks[0]).TryAcquire())
        {
            await Mark(pool);
        }

        await Mark(pool);

        Assert.Equal((0, 2), (Runs(roots[0]), Runs(roots[1])));
        Assert.Empty(notes);
    }

    [Fact]
    public async Task With_every_area_busy_a_build_waits_for_the_first_freed()
    {
        using var second = new TempWorkspace();
        var notes = new List<string>();
        var (pool, roots, locks) = Pool(notes, second);
        var first = new FileLock(locks[0]).TryAcquire()!;
        using var other = new FileLock(locks[1]).TryAcquire();

        var run = Mark(pool);
        await Task.Delay(TimeSpan.FromMilliseconds(300), Token);
        Assert.False(run.IsCompleted);
        first.Dispose();
        await run;

        Assert.Equal((1, 0), (Runs(roots[0]), Runs(roots[1])));
        Assert.Equal(["all 2 build areas are busy; waiting in line"], notes);
    }

    [Fact]
    public async Task A_later_run_of_the_session_starts_in_the_area_its_last_build_took()
    {
        using var second = new TempWorkspace();
        var notes = new List<string>();
        var remembered = Path.Combine(state, "session", "build-area");
        var (first, roots, locks) = Pool(notes, second, remembered);
        using (new FileLock(locks[0]).TryAcquire())
        {
            await Mark(first);
        }

        var (later, _, _) = Pool(notes, second, remembered);
        await Mark(later);
        var (forgetful, _, _) = Pool(notes, second);
        await Mark(forgetful);

        Assert.Equal(roots[1], File.ReadAllText(remembered));
        Assert.Equal((1, 2), (Runs(roots[0]), Runs(roots[1])));
    }

    [Fact]
    public async Task A_lone_area_is_noted_for_the_session_and_a_note_that_cannot_be_kept_costs_nothing()
    {
        using var second = new TempWorkspace();
        var notes = new List<string>();
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        var only = new BuildArea(new LocalAreaFiles(area.Root), new FileLock(Path.Combine(state, "lone", "lock")),
            new AppliedChanges(Path.Combine(state, "lone", "journal.json"), objects), objects);
        var remembered = Path.Combine(state, "session", "build-area");
        var alone = new LocalEnvironment("one", [new LocalArea(only)], new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"), notes.Add, remembered);
        // A folder where the note should be: it cannot be read or written.
        var unreadable = Directory.CreateDirectory(Path.Combine(state, "unreadable")).FullName;
        var (pool, roots, _) = Pool(notes, second, unreadable);

        await Mark(alone);
        await Mark(pool);

        Assert.Equal(area.Root, File.ReadAllText(remembered));
        Assert.Equal(2, Runs(roots[0]) + Runs(roots[1]));
        Assert.Contains(notes, n => n.StartsWith("could not note the build area", StringComparison.Ordinal));
    }
}
