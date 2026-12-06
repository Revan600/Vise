using System.Reflection;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using Vise.Env.Ssh;

namespace Vise.Env.Tests;

/// <summary>The remote lock against a file system in memory: no SSH server needed.</summary>
public sealed class SftpLockTests
{
    private static readonly TimeSpan Stale = TimeSpan.FromMinutes(3);
    private readonly ManualTime time = new();
    private readonly MemorySftp remote;

    public SftpLockTests() => remote = new MemorySftp(time);

    private SftpLock Lock() => new(remote.Client, "/area/lock", time, Stale, TimeSpan.FromSeconds(30));

    [Fact]
    public void One_client_holds_the_lock_and_it_is_free_once_given_back()
    {
        var held = Lock().TryAcquire();

        Assert.NotNull(held);
        Assert.Null(Lock().TryAcquire());
        held.Dispose();
        Assert.NotNull(Lock().TryAcquire());
    }

    [Fact]
    public void A_lock_quiet_for_longer_than_stale_is_taken_over()
    {
        var dead = Lock().TryAcquire();
        var waiting = Lock();

        Assert.Null(waiting.TryAcquire());
        time.Advance(Stale + TimeSpan.FromSeconds(1));

        Assert.NotNull(waiting.TryAcquire());
        Assert.DoesNotContain(remote.Directories, d => d.Contains(".stale-", StringComparison.Ordinal));
        GC.KeepAlive(dead);
    }

    [Fact]
    public void Of_two_clients_taking_over_one_stale_lock_only_one_holds_it()
    {
        Lock().TryAcquire();
        var first = Lock();
        var second = Lock();
        Assert.Null(first.TryAcquire());
        Assert.Null(second.TryAcquire());
        time.Advance(Stale + TimeSpan.FromSeconds(1));

        // The first takes the lock over right after the second has read the stale stamp.
        IDisposable? won = null;
        remote.AfterStampRead = () => won = first.TryAcquire();
        var lost = second.TryAcquire();

        Assert.NotNull(won);
        Assert.Null(lost);
        Assert.Contains("/area/lock", remote.Directories);
        Assert.Contains("/area/lock/owner", remote.Files);
    }

    [Fact]
    public void A_heartbeat_that_runs_after_the_lock_is_given_back_does_not_make_it_again()
    {
        var held = Lock().TryAcquire()!;
        var heartbeat = time.LastCallback!;

        held.Dispose();
        heartbeat();

        Assert.DoesNotContain("/area/lock", remote.Directories);
        Assert.NotNull(Lock().TryAcquire());
    }

    [Fact]
    public void The_heartbeat_keeps_a_held_lock_fresh()
    {
        Lock().TryAcquire();
        var waiting = Lock();
        Assert.Null(waiting.TryAcquire());

        for (var i = 0; i < 10; i++)
        {
            time.Advance(TimeSpan.FromSeconds(30));
            time.LastCallback!();
            Assert.Null(waiting.TryAcquire());
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private long ticks;

        public DateTimeOffset Now { get; private set; } = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

        public Action? LastCallback { get; private set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override long GetTimestamp() => ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by)
        {
            Now += by;
            ticks += by.Ticks;
        }

        // The callback is kept for the test to run when it likes: as a timer would, also after the timer is disposed.
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            LastCallback = () => callback(state);
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Folders and files with the clock's time as their stamp; only the calls the lock and the tree helpers make.</summary>
    private sealed class MemorySftp(ManualTime time)
    {
        private readonly Dictionary<string, DateTime> directories = new(StringComparer.Ordinal) { ["/"] = DateTime.MinValue };
        private readonly Dictionary<string, DateTime> files = new(StringComparer.Ordinal);

        public IEnumerable<string> Directories => directories.Keys;

        /// <summary>Runs once, after the next stamp is read and before it is returned.</summary>
        public Action? AfterStampRead { get; set; }

        public IEnumerable<string> Files => files.Keys;

        public ISftpClient Client => Proxy<ISftpClient>.Create(Call);

        private DateTime Now => time.GetUtcNow().UtcDateTime;

        private static string Parent(string path) => SftpTree.Parent(path);

        private object? Call(string method, object?[] args)
        {
            var path = args.Length > 0 ? args[0] as string : null;
            switch (method)
            {
                case nameof(ISftpClient.Exists):
                    return directories.ContainsKey(path!) || files.ContainsKey(path!);
                case nameof(ISftpClient.CreateDirectory):
                    if (directories.ContainsKey(path!) || files.ContainsKey(path!) || !directories.ContainsKey(Parent(path!)))
                    {
                        throw new SshException($"cannot create {path}");
                    }

                    directories[path!] = Now;
                    return null;
                case nameof(ISftpClient.GetLastWriteTimeUtc):
                    var read = files.TryGetValue(path!, out var f) ? f : directories.TryGetValue(path!, out var d) ? d : throw new SftpPathNotFoundException(path);
                    var hook = AfterStampRead;
                    AfterStampRead = null;
                    hook?.Invoke();
                    return read;
                case nameof(ISftpClient.UploadFile):
                    var target = (string)args[1]!;
                    if (!directories.ContainsKey(Parent(target)))
                    {
                        throw new SftpPathNotFoundException(target);
                    }

                    files[target] = Now;
                    return null;
                case nameof(ISftpClient.RenameFile):
                    var to = (string)args[1]!;
                    if (!directories.ContainsKey(path!) || directories.ContainsKey(to))
                    {
                        throw new SshException($"cannot rename {path} to {to}");
                    }

                    foreach (var (key, stamp) in directories.Where(e => e.Key == path || e.Key.StartsWith(path + "/", StringComparison.Ordinal)).ToList())
                    {
                        directories.Remove(key);
                        directories[to + key[path!.Length..]] = stamp;
                    }

                    foreach (var (key, stamp) in files.Where(e => e.Key.StartsWith(path + "/", StringComparison.Ordinal)).ToList())
                    {
                        files.Remove(key);
                        files[to + key[path!.Length..]] = stamp;
                    }

                    return null;
                case nameof(ISftpClient.ListDirectory):
                    var prefix = path!.TrimEnd('/') + "/";
                    return directories.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && !k[prefix.Length..].Contains('/'))
                        .Select(k => Entry(k, directory: true))
                        .Concat(files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && !k[prefix.Length..].Contains('/')).Select(k => Entry(k, directory: false)))
                        .ToList();
                case nameof(ISftpClient.DeleteFile):
                    return files.Remove(path!) ? null : throw new SftpPathNotFoundException(path);
                case nameof(ISftpClient.DeleteDirectory):
                    return directories.Remove(path!) ? null : throw new SftpPathNotFoundException(path);
                default:
                    throw new NotSupportedException(method);
            }
        }

        private static ISftpFile Entry(string path, bool directory) => Proxy<ISftpFile>.Create((name, _) => name switch
        {
            "get_Name" => path[(path.LastIndexOf('/') + 1)..],
            "get_FullName" => path,
            "get_IsDirectory" => directory,
            "get_IsRegularFile" => !directory,
            "get_IsSymbolicLink" => false,
            _ => throw new NotSupportedException(name),
        });
    }

    private static class Proxy<T>
        where T : class
    {
        public static T Create(Func<string, object?[], object?> handler)
        {
            var proxy = DispatchProxy.Create<T, Handled>();
            ((Handled)(object)proxy).Handler = handler;
            return proxy;
        }
    }

    public class Handled : DispatchProxy
    {
        internal Func<string, object?[], object?> Handler { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!.Name, args ?? []);
    }
}
