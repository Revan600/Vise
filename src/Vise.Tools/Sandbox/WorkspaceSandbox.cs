using Vise.Abstractions.Tools;
using Vise.Workspace;

namespace Vise.Tools.Sandbox;

/// <summary>Paths the tools may touch: inside the workspace root, outside its hidden folders.</summary>
public sealed class WorkspaceSandbox(string root, IReadOnlyCollection<string> hiddenDirectories)
{
    public static readonly IReadOnlyCollection<string> DefaultHidden = [".git", ".vise", ".svn", "bin", "obj", "node_modules"];

    public string Root { get; } = Path.GetFullPath(root);

    public string Resolve(string? relative)
    {
        var path = Path.GetFullPath(Path.Combine(Root, relative is { Length: > 0 } ? relative : "."));
        if (!IsInside(path))
        {
            throw new ToolInputException($"'{relative}' is outside the workspace");
        }

        if (IsHidden(path))
        {
            throw new ToolInputException($"'{relative}' is in a folder the tools do not read");
        }

        return path;
    }

    public string Relative(string fullPath) => Path.GetRelativePath(Root, fullPath).Replace('\\', '/');

    public IEnumerable<string> Files(string directory) => DirectoryWalker.Files(directory, hiddenDirectories);

    private bool IsInside(string path) =>
        path.Equals(Root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private bool IsHidden(string path) =>
        Relative(path).Split('/').Any(part => hiddenDirectories.Contains(part, StringComparer.OrdinalIgnoreCase));
}
