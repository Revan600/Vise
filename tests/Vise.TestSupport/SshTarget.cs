using System.Globalization;

namespace Vise.TestSupport;

/// <summary>
/// A POSIX machine for tests that need one: <c>VISE_TEST_SSH=user@host[:port]|keyFile|SHA256:hostKey|folder</c>.
/// <see cref="Folder"/> is a fresh subfolder of that folder for each instance.
/// </summary>
public sealed record SshTarget(string User, string Host, int Port, string KeyFile, string HostKey, string Folder)
{
    public const string Variable = "VISE_TEST_SSH";

    public static SshTarget? FromEnvironment()
    {
        var value = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split('|');
        var at = parts[0].IndexOf('@', StringComparison.Ordinal);
        var address = parts[0][(at + 1)..];
        var colon = address.LastIndexOf(':');
        var (host, port) = colon < 0 ? (address, 22) : (address[..colon], int.Parse(address[(colon + 1)..], CultureInfo.InvariantCulture));
        return new SshTarget(parts[0][..at], host, port, parts[1], parts[2], $"{parts[3].TrimEnd('/')}/{Guid.NewGuid():N}");
    }
}
