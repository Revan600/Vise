using Vise.Abstractions.Vcs;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Contracts.Events;
using Vise.Vcs.Git;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>
/// The code index of a project: its base from the live folder and from each mounted reference tree,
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
        AppliedChanges? journal, AgentRunner runner, CancellationToken cancellationToken, IVcs? vcs = null)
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

        var mounts = ReferenceTrees.Roots(project, config);

        TreeIndex Base()
        {
            var workspaceSkip = Ignored(vcs, cancellationToken);
            var workspace = Index(Workspace, new WorkingCopyTracker(project.Root, WorkspacePaths.DefaultHidden, Path.Combine(project.ViseDir, "cache", "tracker.bin"), workspaceSkip), journal);
            if (mounts.Count == 0)
            {
                return workspace;
            }

            // Exclude workspace files shadowed by a mount so the index matches what ExternalTrees exposes.
            var files = workspace.Files.Where(f => !mounts.Any(m => TreeMount.IsUnder(f.Path, m.Mount))).ToList();
            foreach (var (mount, root) in mounts)
            {
                var treeSkip = ProjectSetup.IsGitCheckout(root) ? Ignored(new GitVcs(root), cancellationToken) : null;
                var tracker = new WorkingCopyTracker(root, WorkspacePaths.DefaultHidden, Path.Combine(project.ViseDir, "cache", "trees", ReferenceTrees.CacheKey(mount), "tracker.bin"), treeSkip);
                files.AddRange(Index(mount, tracker, null).Files.Select(f => f with { Path = $"{mount}/{f.Path}" }));
            }

            return new TreeIndex(files);
        }

        return new CodeIndex(Base, changes, read, builder, [.. mounts.Select(m => m.Mount)]);
    }

    private static Func<string, bool>? Ignored(IVcs? vcs, CancellationToken cancellationToken)
    {
        if (vcs is null)
        {
            return null;
        }

        try
        {
            var ignored = vcs.IgnoredEntriesAsync(cancellationToken).GetAwaiter().GetResult();
            return ignored.Count > 0 ? ignored.Contains : null;
        }
        catch (VcsException)
        {
            return null;
        }
    }
}
