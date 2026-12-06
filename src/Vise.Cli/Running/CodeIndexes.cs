using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Contracts.Events;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>
/// The code index of a project: its base from the live folder and from each reference tree (under <c>ext/&lt;name&gt;/</c>),
/// each through the shared cache, and the work's changes on top.
/// </summary>
internal static class CodeIndexes
{
    private const long Megabyte = 1024 * 1024;
    private const string Workspace = "workspace";

    /// <param name="changes">The work's changed files: path to content, or null for a deleted file.</param>
    /// <param name="journal">Changes another run applied to the live folder for a build; the index reads the originals.</param>
    public static CodeIndex Create(
        ProjectPaths project, ProjectConfig config, SourceText text, Func<IReadOnlyDictionary<string, byte[]?>> changes, Func<string, byte[]?> read,
        AppliedChanges? journal, AgentRunner runner, CancellationToken cancellationToken)
    {
        var catalog = LanguageCatalog.Load(Path.Combine(project.ViseDir, "languages"));
        var builder = new IndexBuilder(catalog, text);
        var store = new IndexStore(Path.Combine(project.ViseDir, "cache", "index"), config.Code.CacheLimitMegabytes * Megabyte);
        TreeIndex Index(string name, WorkingCopyTracker tracker, AppliedChanges? applied)
        {
            var sources = LiveFiles.Scan(tracker, p => catalog.ForFile(p) is not null, WorkSessions.Objects(project), applied)
                .Select(f => new SourceFile(f.Path, f.Hash, f.Read)).ToList();
            var (index, stats) = store.GetOrBuild(sources, builder, cancellationToken);
            runner.Record(new CodeIndexReady(DateTimeOffset.UtcNow, stats.Source, stats.Files, stats.Reused, stats.Parsed,
                (long)stats.Elapsed.TotalMilliseconds, (long)stats.Waited.TotalMilliseconds, name));
            return index;
        }

        TreeIndex Base()
        {
            var workspace = Index(Workspace, new WorkingCopyTracker(project.Root, WorkspacePaths.DefaultHidden, Path.Combine(project.ViseDir, "cache", "tracker.bin")), journal);
            if (config.Trees.Count == 0)
            {
                return workspace;
            }

            var files = workspace.Files.ToList();
            foreach (var (name, root) in ReferenceTrees.Roots(project, config))
            {
                var tracker = new WorkingCopyTracker(root, WorkspacePaths.DefaultHidden, Path.Combine(project.ViseDir, "cache", "trees", name, "tracker.bin"));
                files.AddRange(Index(name, tracker, null).Files.Select(f => f with { Path = $"{ExternalTrees.Prefix}{name}/{f.Path}" }));
            }

            return new TreeIndex(files);
        }

        return new CodeIndex(Base, changes, read, builder);
    }
}
