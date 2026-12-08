using System.Security.Cryptography;
using System.Text;
using Vise.Abstractions.Work;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>The read-only reference trees a project names in <c>trees</c>, overlaid at workspace-relative mount paths.</summary>
internal static class ReferenceTrees
{
    public static IReadOnlyList<(string Mount, string Root)> Roots(ProjectPaths project, ProjectConfig config)
    {
        var user = UserPaths.FromEnvironment();
        var roots = new List<(string Mount, string Root)>();
        foreach (var (raw, folder) in config.Trees.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            if (!TreeMount.TryNormalize(raw, out var mount, out var error))
            {
                throw new ConfigException($"tree mount '{raw}' in .vise/vise.json: {error}");
            }

            if (roots.FirstOrDefault(r => TreeMount.Overlaps(r.Mount, mount)) is { Mount: { Length: > 0 } other })
            {
                throw new ConfigException($"tree mount '{mount}' in .vise/vise.json overlaps '{other}'");
            }

            var root = Path.GetFullPath(Path.Combine(project.Root, user.Expand(folder)));
            roots.Add((mount, Directory.Exists(root) ? root : throw new ConfigException($"tree '{mount}': no folder {root}")));
        }

        roots.Sort((a, b) => string.CompareOrdinal(a.Mount, b.Mount));
        return roots;
    }

    /// <summary>A flat, cross-platform cache folder name for a mount point.</summary>
    public static string CacheKey(string mount) =>
        "tree-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(mount.ToLowerInvariant())))[..12];

    /// <summary>The workspace with the trees overlaid; the workspace itself when there are none.</summary>
    public static IWorkspaceFiles Mount(IWorkspaceFiles work, ProjectPaths project, ProjectConfig config)
    {
        var roots = Roots(project, config);
        return roots.Count == 0
            ? work
            : new ExternalTrees(work, roots.ToDictionary(r => r.Mount, r => (IWorkspaceFiles)new DirectoryFiles(r.Root, WorkSessions.Paths), StringComparer.Ordinal));
    }

    /// <summary>What the agent is told about the trees; empty without any.</summary>
    public static string Describe(ProjectPaths project, ProjectConfig config)
    {
        var roots = Roots(project, config);
        return roots.Count == 0
            ? ""
            : "# Reference trees\n\nRead-only codebases overlaid into the workspace at these paths; read, search and find in them like workspace files, without changing them. "
              + "grep reaches them only when you give a path in or above the mount; read with a symbol and no path looks there when the work's code "
              + "defines no such name.\n"
              + string.Concat(roots.Select(r => $"- {r.Mount}/\n"));
    }
}
