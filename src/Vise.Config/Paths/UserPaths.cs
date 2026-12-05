using System.Security.Cryptography;
using System.Text;

namespace Vise.Config.Paths;

/// <summary>The user's Vise home: <c>VISE_HOME</c>, or <c>~/.vise</c>.</summary>
public sealed class UserPaths(string userProfile, string? viseHome)
{
    private const int ProjectHashChars = 8;

    public string Home { get; } = viseHome is { Length: > 0 } ? viseHome : Path.Combine(userProfile, ".vise");

    public string ProvidersFile => Path.Combine(Home, "providers.json");

    public string Expand(string path) =>
        path.StartsWith('~') ? Path.Combine(userProfile, path[1..].TrimStart('/', '\\')) : path;

    /// <summary>
    /// A session's working copy: outside the project, so the project's own build tools never see the copies.
    /// </summary>
    public string Slot(string projectRoot, string zone)
    {
        var full = Path.GetFullPath(projectRoot);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant())))[..ProjectHashChars];
        return Path.Combine(Home, "slots", $"{Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar))}-{hash}", zone);
    }

    public static UserPaths FromEnvironment() =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("VISE_HOME"));
}
