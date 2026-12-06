using System.Text;
using Vise.Abstractions.Env;
using Vise.Env.Commands;
using Vise.Env.Ssh;
using Vise.TestSupport;
using Vise.Workspace;

namespace Vise.Env.Tests;

/// <summary>Needs a POSIX machine (<see cref="SshTarget"/>); each test works in a fresh subfolder and removes it.</summary>
public sealed class SshEnvironmentTests : IDisposable
{
    private readonly string state = Directory.CreateTempSubdirectory("vise-ssh-state-").FullName;
    private readonly SshSettings? settings = SshTarget.FromEnvironment() is { } t ? new SshSettings(t.Host, t.Port, t.User, t.KeyFile, t.HostKey, t.Folder) : null;

    public void Dispose()
    {
        if (settings is not null)
        {
            using var connection = SshConnection.Open(settings);
            SftpTree.DeleteTree(connection.Files, connection.Area);
        }

        Directory.Delete(state, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SshSettings Settings
    {
        get
        {
            Assert.SkipWhen(settings is null, $"set {SshTarget.Variable} to run against a machine");
            return settings!;
        }
    }

    private ObjectStore Objects => new(Path.Combine(state, "objects"));

    private AppliedChanges Journal => new(Path.Combine(state, "journal.json"), Objects);

    private SshEnvironment Environment(SshSettings with) =>
        new("ssh", with, Journal, Objects, new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"), _ => { }, TimeProvider.System);

    private static CommandSpec Command(string command, double timeoutSeconds = 60) =>
        new(command, TimeSpan.FromSeconds(timeoutSeconds), TimeSpan.FromSeconds(60));

    private void Seed(params (string Path, string Content)[] files)
    {
        using var connection = SshConnection.Open(Settings);
        foreach (var (path, content) in files)
        {
            SftpTree.Upload(connection.Files, SftpTree.Join(connection.Area, path), Encoding.UTF8.GetBytes(content));
        }
    }

    private string Remote(string command)
    {
        using var connection = SshConnection.Open(Settings);
        using var run = connection.Shell.RunCommand($"cd {SshShell.Quote(connection.Area)} && {command}");
        return run.Result;
    }

    [Fact]
    public async Task The_work_is_applied_there_and_the_area_is_put_back()
    {
        Seed(("a.txt", "a long original"), ("gone.txt", "g"));
        var results = Path.Combine(state, "results");
        var changes = new Dictionary<string, byte[]?> { ["a.txt"] = "w"u8.ToArray(), ["new/b.txt"] = "b"u8.ToArray(), ["gone.txt"] = null };

        var ran = (await Environment(Settings).RunAsync(changes,
            [Command("cat a.txt new/b.txt"), Command("test ! -e gone.txt"), Command("mkdir -p {results}/x && echo r > {results}/x/r.xml")],
            results, Token)).Commands;

        Assert.All(ran, r => Assert.True(r.Succeeded, r.Tail));
        Assert.Equal("wb", ran[0].Tail.Replace("\n", "", StringComparison.Ordinal));
        Assert.Equal("r\n", File.ReadAllText(Path.Combine(results, "x", "r.xml")));
        Assert.Equal("a long original|g|no", Remote("printf '%s|%s|' \"$(cat a.txt)\" \"$(cat gone.txt)\"; test -e new/b.txt && echo yes || echo no").Trim());
        Assert.False(Journal.Active);
    }

    [Fact]
    public async Task A_manifest_sync_brings_the_area_to_the_base_uploading_only_what_changed()
    {
        var notes = new List<string>();
        var baseFiles = new List<LiveFile>
        {
            new("a.txt", "h1", () => "one"u8.ToArray()),
            new("dir/b.txt", "h2", () => "two"u8.ToArray()),
            new("gone.txt", "h3", () => "old"u8.ToArray()),
        };
        SshEnvironment Synced() => new("ssh", Settings, Journal, Objects, new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"),
            notes.Add, TimeProvider.System, () => baseFiles);

        await Synced().RunAsync(new Dictionary<string, byte[]?>(), [Command("true")], Path.Combine(state, "results"), Token);
        baseFiles[0] = new LiveFile("a.txt", "h1b", () => "ONE"u8.ToArray());
        baseFiles.RemoveAt(2);
        var run = await Synced().RunAsync(new Dictionary<string, byte[]?>(), [Command("cat a.txt dir/b.txt; test ! -e gone.txt")], Path.Combine(state, "results"), Token);

        Assert.True(run.Commands[0].Succeeded, run.Commands[0].Tail);
        Assert.Equal("ONEtwo", run.Commands[0].Tail.Trim());
        Assert.Equal(["3 uploaded, 0 deleted", "1 uploaded, 1 deleted"], notes.Select(n => n[(n.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
    }

    [Fact]
    public async Task A_command_past_its_limit_is_stopped_with_everything_it_started()
    {
        Seed(("keep.txt", "k"));

        var ran = (await Environment(Settings).RunAsync(new Dictionary<string, byte[]?>(),
            [Command("sh -c 'sleep 6173' & sleep 6173", timeoutSeconds: 2)], Path.Combine(state, "results"), Token)).Commands;

        Assert.Equal(CommandEnd.TimedOut, Assert.Single(ran).End);
        Assert.Equal("0", Remote("pgrep -u \"$(id -u)\" -f 'sleep 617[3]' | wc -l").Trim());
    }

    [Fact]
    public async Task A_host_key_other_than_the_pinned_one_is_refused()
    {
        var ran = (await Environment(Settings with { HostKey = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" })
            .RunAsync(new Dictionary<string, byte[]?>(), [Command("true")], Path.Combine(state, "results"), Token)).Commands;

        var result = Assert.Single(ran);
        Assert.False(result.Succeeded);
        Assert.Contains("not the pinned", result.Tail);
    }

    [Fact]
    public async Task A_lock_left_by_a_dead_run_is_taken_over_once_it_stops_changing()
    {
        using var connection = SshConnection.Open(Settings);
        var directory = SftpTree.Join(connection.Area, "lock");
        SftpTree.CreateDirectories(connection.Files, directory);
        var live = new SftpLock(connection.Files, SftpTree.Join(connection.Area, "live"), TimeProvider.System);
        var stale = TimeSpan.FromSeconds(1);
        var waiting = new SftpLock(connection.Files, directory, TimeProvider.System, stale, SftpLock.DefaultHeartbeat);

        using (var held = live.TryAcquire())
        {
            Assert.NotNull(held);
            Assert.Null(new SftpLock(connection.Files, SftpTree.Join(connection.Area, "live"), TimeProvider.System).TryAcquire());
        }

        Assert.Null(waiting.TryAcquire());
        await Task.Delay(TimeSpan.FromSeconds(2.5), Token);
        using var taken = waiting.TryAcquire();
        Assert.NotNull(taken);
    }
}
