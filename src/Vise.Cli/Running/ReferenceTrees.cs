using System.Text.RegularExpressions;
using Vise.Abstractions.Work;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>The read-only reference trees a project names in <c>trees</c>, mounted under <c>ext/&lt;name&gt;/</c>.</summary>
internal static partial class ReferenceTrees
{
    public static IReadOnlyList<(string Name, string Root)> Roots(ProjectPaths project, ProjectConfig config)
    {
        var user = UserPaths.FromEnvironment();
        var roots = new List<(string, string)>();
        foreach (var (name, folder) in config.Trees.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            if (!TreeName().IsMatch(name))
            {
                throw new ConfigException($"tree name '{name}' in .vise/vise.json: use letters, digits, - and _");
            }

            var root = Path.GetFullPath(Path.Combine(project.Root, user.Expand(folder)));
            roots.Add((name, Directory.Exists(root) ? root : throw new ConfigException($"tree '{name}': no folder {root}")));
        }

        return roots;
    }

    /// <summary>The workspace with the trees mounted; the workspace itself when there are none.</summary>
    public static IWorkspaceFiles Mount(IWorkspaceFiles work, ProjectPaths project, ProjectConfig config)
    {
        var roots = Roots(project, config);
        return roots.Count == 0
            ? work
            : new ExternalTrees(work, roots.ToDictionary(r => r.Name, r => (IWorkspaceFiles)new DirectoryFiles(r.Root, WorkSessions.Paths), StringComparer.Ordinal));
    }

    /// <summary>What the agent is told about the trees; empty without any.</summary>
    public static string Describe(ProjectPaths project, ProjectConfig config)
    {
        var roots = Roots(project, config);
        return roots.Count == 0
            ? ""
            : "# Reference trees\n\nRead-only codebases besides the workspace; read, search and find in them by these paths. "
              + "grep reaches them only when you give such a path; read with a symbol and no path looks there when the work's code "
              + "defines no such name.\n"
              + string.Concat(roots.Select(r => $"- {ExternalTrees.Prefix}{r.Name}/\n"));
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\z")]
    private static partial Regex TreeName();
}
