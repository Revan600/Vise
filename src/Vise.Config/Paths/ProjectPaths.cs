namespace Vise.Config.Paths;

/// <summary>A project's root and its <c>.vise</c> folder.</summary>
public sealed class ProjectPaths(string root)
{
    public string Root { get; } = Path.GetFullPath(root);

    public string ViseDir => Path.Combine(Root, ".vise");

    public string SessionDir(string zone) => Path.Combine(ViseDir, "sessions", zone);
}
