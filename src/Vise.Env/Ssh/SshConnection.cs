using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Vise.Env.Ssh;

/// <param name="Area">The build area on the remote machine; relative paths and <c>~/</c> start at the user's home.</param>
/// <param name="HostKey">The pinned host key, <c>SHA256:...</c> as <c>ssh-keygen -lf</c> prints it.</param>
public sealed record SshSettings(string Host, int Port, string User, string KeyFile, string HostKey, string Area);

public sealed class SshEnvironmentException(string message) : Exception(message);

/// <summary>A command channel and a file channel to one machine whose host key matched the pinned one.</summary>
public sealed class SshConnection : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);
    private const string Sha256Prefix = "SHA256:";

    private SshConnection(SshClient shell, SftpClient files, string area)
    {
        Shell = shell;
        Files = files;
        Area = area;
    }

    public SshClient Shell { get; }

    public SftpClient Files { get; }

    /// <summary>The build area as an absolute path.</summary>
    public string Area { get; }

    public static SshConnection Open(SshSettings settings)
    {
        var expected = settings.HostKey.StartsWith(Sha256Prefix, StringComparison.Ordinal) ? settings.HostKey[Sha256Prefix.Length..] : settings.HostKey;
        string? seen = null;
        void Check(object? sender, HostKeyEventArgs e)
        {
            seen = e.FingerPrintSHA256;
            e.CanTrust = expected.Length > 0 && string.Equals(e.FingerPrintSHA256, expected, StringComparison.Ordinal);
        }

        var info = new ConnectionInfo(settings.Host, settings.Port, settings.User,
            new PrivateKeyAuthenticationMethod(settings.User, new PrivateKeyFile(settings.KeyFile))) { Timeout = ConnectTimeout };
        var shell = new SshClient(info) { KeepAliveInterval = KeepAlive };
        var files = new SftpClient(info) { KeepAliveInterval = KeepAlive };
        shell.HostKeyReceived += Check;
        files.HostKeyReceived += Check;
        try
        {
            shell.Connect();
            files.Connect();
            return new SshConnection(shell, files, Absolute(settings.Area, files.WorkingDirectory));
        }
        catch (SshConnectionException) when (seen is not null && seen != expected)
        {
            shell.Dispose();
            files.Dispose();
            throw new SshEnvironmentException(expected.Length == 0
                ? $"no hostKey pinned for {settings.Host}; it presents {Sha256Prefix}{seen}: check it out of band and set hostKey"
                : $"the host key of {settings.Host} is {Sha256Prefix}{seen}, not the pinned {settings.HostKey}");
        }
        catch
        {
            shell.Dispose();
            files.Dispose();
            throw;
        }
    }

    /// <summary>Failures of the machine or the network, as opposed to bugs.</summary>
    public static bool IsConnectionFailure(Exception e) => e is SshException or SocketException or SshEnvironmentException or IOException;

    public void Dispose()
    {
        Shell.Dispose();
        Files.Dispose();
    }

    private static string Absolute(string area, string home)
    {
        var relative = area.StartsWith('~') ? area[1..].TrimStart('/') : area;
        var full = relative.StartsWith('/') ? relative : relative.Length == 0 ? home : $"{home.TrimEnd('/')}/{relative}";
        return full.Length > 1 ? full.TrimEnd('/') : full;
    }
}
