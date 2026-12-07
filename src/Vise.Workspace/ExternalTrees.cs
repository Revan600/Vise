using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Workspace;

/// <summary>
/// The workspace with read-only reference trees mounted at <c>ext/&lt;name&gt;/</c>: other codebases the agent reads
/// (a server's source, an engine) but never changes. Listing the whole workspace leaves them out; asking for
/// <c>ext/&lt;name&gt;</c> reaches them.
/// </summary>
public sealed class ExternalTrees(IWorkspaceFiles work, IReadOnlyDictionary<string, IWorkspaceFiles> trees) : IWorkspaceFiles
{
    public const string Prefix = "ext/";

    public IReadOnlyCollection<string> Names => [.. trees.Keys];

    public string DisplayRoot => work.DisplayRoot;

    public string Normalize(string? path) => work.Normalize(path);

    public bool FileExists(string path) => Route(path) is var (tree, rest) ? tree is not null && tree.FileExists(rest) : work.FileExists(path);

    public bool DirectoryExists(string path) =>
        path.TrimEnd('/') == Prefix.TrimEnd('/') && trees.Count > 0
        || (Route(path) is var (tree, rest) ? tree is not null && (rest.Length == 0 || tree.DirectoryExists(rest)) : work.DirectoryExists(path));

    public bool Hidden(string path) => Route(path) is var (tree, rest) ? tree is not null && tree.Hidden(rest) : work.Hidden(path);

    public byte[] Read(string path) => Route(path) is var (tree, rest)
        ? tree?.Read(rest) ?? throw new FileNotFoundException($"no file {path}")
        : work.Read(path);

    public IEnumerable<string> Files(string directory)
    {
        if (directory.TrimEnd('/') == Prefix.TrimEnd('/'))
        {
            return trees.SelectMany(t => t.Value.Files("").Select(f => $"{Prefix}{t.Key}/{f}"));
        }

        return Route(directory) is var (tree, rest)
            ? tree?.Files(rest).Select(f => Mounted(directory, f)) ?? []
            : work.Files(directory);
    }

    public void Write(string path, byte[] content)
    {
        ReadOnly(path);
        work.Write(path, content);
    }

    public void Delete(string path)
    {
        ReadOnly(path);
        work.Delete(path);
    }

    private void ReadOnly(string path)
    {
        if (Route(path) is not null)
        {
            throw new ToolInputException($"{path} is in a reference tree, which is read-only");
        }
    }

    // A tree and the path inside it; null for a workspace path. A missing tree gives a null tree.
    private (IWorkspaceFiles? Tree, string Inner)? Route(string path)
    {
        if (!path.StartsWith(Prefix, StringComparison.Ordinal) || trees.Count == 0)
        {
            return null;
        }

        var inner = path[Prefix.Length..];
        var slash = inner.IndexOf('/', StringComparison.Ordinal);
        var (name, rest) = slash < 0 ? (inner, "") : (inner[..slash], inner[(slash + 1)..]);
        return (trees.GetValueOrDefault(name), rest);
    }

    private static string Mounted(string directory, string inner) => $"{Prefix}{directory[Prefix.Length..].Split('/')[0]}/{inner}";
}
