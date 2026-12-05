namespace Vise.Config.Paths;

/// <summary>A project's root and its <c>.vise</c> folder.</summary>
public sealed class ProjectPaths(string root)
{
    /// <summary>What a project's <c>.vise</c> keeps out of version control.</summary>
    public static readonly IReadOnlyList<string> Untracked = ["local.json", "cache/", "sessions/"];

    public string Root { get; } = Path.GetFullPath(root);

    public string ViseDir => Path.Combine(Root, ".vise");

    public string ObjectsDir => Path.Combine(ViseDir, "cache", "objects");

    public string SessionDir(string zone) => Path.Combine(ViseDir, "sessions", zone);
}
