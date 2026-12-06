using System.Text.RegularExpressions;

namespace Vise.Config.Paths;

/// <summary>A project's root and its <c>.vise</c> folder.</summary>
public sealed partial class ProjectPaths(string root)
{
    /// <summary>What a project's <c>.vise</c> keeps out of version control.</summary>
    public static readonly IReadOnlyList<string> Untracked = ["local.json", "cache/", "sessions/"];

    public string Root { get; } = Path.GetFullPath(root);

    public string ViseDir => Path.Combine(Root, ".vise");

    public string ObjectsDir => Path.Combine(ViseDir, "cache", "objects");

    /// <exception cref="ConfigException">The zone is no plain name: it names a folder of its own under the sessions.</exception>
    public string SessionDir(string zone) => Path.Combine(ViseDir, "sessions", Zone(zone));

    /// <summary>A zone name as a folder may take it: letters, digits, <c>.</c>, <c>-</c> and <c>_</c>, not starting with a dot.</summary>
    public static string Zone(string zone) => ZoneName().IsMatch(zone)
        ? zone
        : throw new ConfigException($"zone '{zone}': use letters, digits, '.', '-' and '_', starting with a letter or digit");

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex ZoneName();
}
