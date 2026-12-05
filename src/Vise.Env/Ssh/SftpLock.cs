using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Vise.Env.Areas;

namespace Vise.Env.Ssh;

/// <summary>
/// A lock folder on the remote machine: creating a folder succeeds for one client only. The holder rewrites a file in
/// it on every heartbeat; a lock whose file has not changed for <paramref name="stale"/>, by this machine's clock, was
/// left by a dead run and is taken over.
/// </summary>
public sealed class SftpLock(SftpClient sftp, string directory, TimeProvider time, TimeSpan stale, TimeSpan heartbeat) : IAreaLock
{
    public static readonly TimeSpan DefaultStale = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(30);

    private DateTime? seenStamp;
    private long seenAt;

    public SftpLock(SftpClient sftp, string directory, TimeProvider time) : this(sftp, directory, time, DefaultStale, DefaultHeartbeat)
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

            SftpTree.DeleteTree(sftp, directory);
            if (!TryCreate())
            {
                return null;
            }
        }

        seenStamp = null;
        Touch();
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

    private void Touch() =>
        SftpTree.Upload(sftp, Owner, Encoding.UTF8.GetBytes($"{System.Environment.MachineName} {System.Environment.ProcessId} {DateTime.UtcNow:O}\n"));

    private void TouchQuietly()
    {
        try
        {
            Touch();
        }
        catch (Exception e) when (IsLost(e))
        {
        }
    }

    private void Release()
    {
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
