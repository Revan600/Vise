namespace Vise.Config.Paths;

/// <summary>The user's Vise home: <c>VISE_HOME</c>, or <c>~/.vise</c>.</summary>
public sealed class UserPaths(string userProfile, string? viseHome)
{
    public string Home { get; } = viseHome is { Length: > 0 } ? viseHome : Path.Combine(userProfile, ".vise");

    public string ProvidersFile => Path.Combine(Home, "providers.json");

    public string Expand(string path) =>
        path.StartsWith('~') ? Path.Combine(userProfile, path[1..].TrimStart('/', '\\')) : path;

    public static UserPaths FromEnvironment() =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("VISE_HOME"));
}
