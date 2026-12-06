using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Vise.Env.Areas;

namespace Vise.Env.Ssh;

/// <summary>
/// A lock folder on the remote machine: creating a folder succeeds for one client only. The holder rewrites a file in
/// it on every heartbeat; a lock whose file has not changed for <paramref name="stale"/>, by this machine's clock, was
/// left by a dead run and is taken over: renamed aside (one client wins the rename), checked to be the one seen stale,
/// and only then removed.
/// </summary>
public sealed class SftpLock(ISftpClient sftp, string directory, TimeProvider time, TimeSpan stale, TimeSpan heartbeat) : IAreaLock
{
    public static readonly TimeSpan DefaultStale = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(30);

    private readonly Lock gate = new();
    private DateTime? seenStamp;
    private long seenAt;
    private bool held;

    public SftpLock(ISftpClient sftp, string directory, TimeProvider time) : this(sftp, directory, time, DefaultStale, DefaultHeartbeat)
    {
    }

    private string Owner => SftpTree.Join(directory, "owner");

    public IDisposable? TryAcquire()
    {
        SftpTree.CreateDirectories(sftp, SftpTree.Parent(directory));
        if (!TryCreate())
        {
            if (!Abandoned())
            {
                return null;
            }

            if (!TakeOver() || !TryCreate())
            {
                return null;
            }
        }

        seenStamp = null;
        lock (gate)
        {
            held = true;
            Touch();
        }

        return new Held(this, time.CreateTimer(_ => TouchQuietly(), null, heartbeat, heartbeat));
    }

    private bool TryCreate()
    {
        try
        {
            sftp.CreateDirectory(directory);
            return true;
        }
        catch (SshException) when (sftp.Exists(directory))
        {
            return false;
        }
    }

    private bool Abandoned()
    {
        DateTime stamp;
        try
        {
            stamp = sftp.Exists(Owner) ? sftp.GetLastWriteTimeUtc(Owner) : sftp.GetLastWriteTimeUtc(directory);
        }
        catch (SftpPathNotFoundException)
        {
            return false;
        }

        if (stamp != seenStamp)
        {
            seenStamp = stamp;
            seenAt = time.GetTimestamp();
            return false;
        }

        return time.GetElapsedTime(seenAt) > stale;
    }

    // The stale lock goes aside under a name of this client's own; another client taking it over at the same time fails
    // its rename. One that came alive meanwhile (a new stamp) goes back.
    private bool TakeOver()
    {
        var aside = $"{directory.TrimEnd('/')}.stale-{Guid.NewGuid():N}";
        try
        {
            sftp.RenameFile(directory, aside);
        }
        catch (SshException)
        {
            return false;
        }

        var owner = SftpTree.Join(aside, "owner");
        var stamp = sftp.Exists(owner) ? sftp.GetLastWriteTimeUtc(owner) : sftp.GetLastWriteTimeUtc(aside);
        if (stamp != seenStamp)
        {
            try
            {
                sftp.RenameFile(aside, directory);
            }
            catch (SshException)
            {
                // The folder was made again meanwhile: the live holder's heartbeat no longer finds its file and stops.
                SftpTree.DeleteTree(sftp, aside);
            }

            return false;
        }

        SftpTree.DeleteTree(sftp, aside);
        return true;
    }

    // Into the lock folder only: a heartbeat must not make the folder again once the lock is given back or taken over.
    private void Touch()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes($"{System.Environment.MachineName} {System.Environment.ProcessId} {DateTime.UtcNow:O}\n"));
        sftp.UploadFile(stream, Owner, canOverride: true);
    }

    private void TouchQuietly()
    {
        lock (gate)
        {
            if (!held)
            {
                return;
            }

            try
            {
                Touch();
            }
            catch (Exception e) when (IsLost(e))
            {
            }
        }
    }

    private void Release()
    {
        // A heartbeat running now finishes first; none writes after this.
        lock (gate)
        {
            held = false;
        }

        try
        {
            SftpTree.DeleteTree(sftp, directory);
        }
        catch (Exception e) when (IsLost(e))
        {
        }
    }

    // With the connection gone the heartbeat stops, and the lock goes stale on its own.
    private static bool IsLost(Exception e) => e is SshException or SocketException or ObjectDisposedException or IOException;

    private sealed class Held(SftpLock owner, ITimer heartbeat) : IDisposable
    {
        public void Dispose()
        {
            heartbeat.Dispose();
            owner.Release();
        }
    }
}
