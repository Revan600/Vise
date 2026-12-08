using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Workspace;

/// <summary>
/// The workspace with read-only reference trees overlaid at workspace-relative mount points (for example
/// <c>third_party/blink</c>): other codebases the agent reads (an upstream engine, a server) but never changes. Listing
/// the whole workspace leaves them out; asking for a mount or a folder containing it reaches them.
/// </summary>
public sealed class ExternalTrees : IWorkspaceFiles
{
    private readonly IWorkspaceFiles work;
    private readonly (string Mount, string Prefix, IWorkspaceFiles Tree)[] entries;

    public ExternalTrees(IWorkspaceFiles work, IReadOnlyDictionary<string, IWorkspaceFiles> trees)
    {
        this.work = work;
        entries = [.. trees
            .Select(t => (Mount: t.Key.Replace('\\', '/').Trim('/'), Tree: t.Value))
            .OrderBy(e => e.Mount, StringComparer.Ordinal)
            .Select(e => (e.Mount, Prefix: e.Mount + "/", e.Tree))];
    }

    public IReadOnlyList<string> Mounts => [.. entries.Select(e => e.Mount)];

    public string DisplayRoot => work.DisplayRoot;

    public string Normalize(string? path) => work.Normalize(path);

    public bool FileExists(string path)
    {
        var clean = work.Normalize(path);
        return RouteClean(clean) is var (_, tree, rest) ? rest.Length > 0 && tree.FileExists(rest) : work.FileExists(clean);
    }

    public bool DirectoryExists(string path)
    {
        var clean = work.Normalize(path);
        if (RouteClean(clean) is var (_, tree, rest))
        {
            return rest.Length == 0 || tree.DirectoryExists(rest);
        }

        return HasMountUnder(clean) || work.DirectoryExists(clean);
    }

    public bool Hidden(string path)
    {
        var clean = work.Normalize(path);
        return RouteClean(clean) is var (_, tree, rest) ? rest.Length > 0 && tree.Hidden(rest) : work.Hidden(clean);
    }

    public byte[] Read(string path)
    {
        var clean = work.Normalize(path);
        return RouteClean(clean) is var (_, tree, rest)
            ? rest.Length > 0 ? tree.Read(rest) : throw new FileNotFoundException($"no file {clean}")
            : work.Read(clean);
    }

    public IEnumerable<string> Files(string directory)
    {
        var clean = work.Normalize(directory);
        if (RouteClean(clean) is var (mount, tree, rest))
        {
            return tree.Files(rest).Select(f => $"{mount}/{f}");
        }

        var local = work.Files(clean).Where(f => RouteClean(f) is null);
        if (clean.Length == 0)
        {
            return local;
        }

        var under = clean + "/";
        var mounted = entries
            .Where(e => e.Mount.StartsWith(under, StringComparison.Ordinal))
            .SelectMany(e => e.Tree.Files("").Select(f => $"{e.Mount}/{f}"));
        return local.Concat(mounted);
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
        var clean = work.Normalize(path);
        if (RouteClean(clean) is var (mount, _, _))
        {
            throw new ToolInputException($"{clean} is in read-only mount '{mount}'");
        }
    }

    // A mounted tree and the path inside it; null for a workspace path.
    private (string Mount, IWorkspaceFiles Tree, string Inner)? RouteClean(string clean)
    {
        if (clean.Length == 0 || entries.Length == 0)
        {
            return null;
        }

        foreach (var (mount, prefix, tree) in entries)
        {
            if (clean == mount)
            {
                return (mount, tree, "");
            }

            if (clean.StartsWith(prefix, StringComparison.Ordinal))
            {
                return (mount, tree, clean[prefix.Length..]);
            }
        }

        return null;
    }

    private bool HasMountUnder(string clean)
    {
        if (entries.Length == 0)
        {
            return false;
        }

        if (clean.Length == 0)
        {
            return true;
        }

        var under = clean + "/";
        foreach (var (mount, _, _) in entries)
        {
            if (mount.StartsWith(under, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
