using System.Collections.Concurrent;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Contracts.Events;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>The code index of a project: its base from the live folder through the shared cache, the work's changes on top.</summary>
internal static class CodeIndexes
{
    private const long Megabyte = 1024 * 1024;

    /// <param name="changes">The work's changed files: path to content, or null for a deleted file.</param>
    /// <param name="journal">Changes another run applied to the live folder for a build; the index reads the originals.</param>
    public static CodeIndex Create(
        ProjectPaths project, ProjectConfig config, Func<IReadOnlyDictionary<string, byte[]?>> changes, Func<string, byte[]?> read,
        AppliedChanges? journal, AgentRunner runner, CancellationToken cancellationToken)
    {
        var catalog = LanguageCatalog.Load(Path.Combine(project.ViseDir, "languages"));
        var builder = new IndexBuilder(catalog, new SourceText(config.Code.FallbackEncodings));
        TreeIndex Base()
        {
            var store = new IndexStore(Path.Combine(project.ViseDir, "cache", "index"), config.Code.CacheLimitMegabytes * Megabyte);
            var (index, stats) = store.GetOrBuild(Sources(project, catalog, journal), builder, cancellationToken);
            runner.Record(new CodeIndexReady(DateTimeOffset.UtcNow, stats.Source, stats.Files, stats.Reused, stats.Parsed,
                (long)stats.Elapsed.TotalMilliseconds, (long)stats.Waited.TotalMilliseconds));
            return index;
        }

        return new CodeIndex(Base, changes, read, builder);
    }

    private static List<SourceFile> Sources(ProjectPaths project, LanguageCatalog catalog, AppliedChanges? journal)
    {
        var tracker = new WorkingCopyTracker(project.Root, WorkspacePaths.DefaultHidden, Path.Combine(project.ViseDir, "cache", "tracker.bin"));
        var read = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        var scanned = tracker.Scan(onRead: (path, content) =>
        {
            if (catalog.ForFile(path) is not null)
            {
                read[path] = content;
            }
        });
        var originals = journal is { Active: true } ? journal.Read().ToDictionary(c => c.Path, StringComparer.Ordinal) : [];
        var objects = WorkSessions.Objects(project);
        var sources = new List<SourceFile>();
        foreach (var (path, file) in scanned)
        {
            if (catalog.ForFile(path) is null)
            {
                continue;
            }

            if (originals.TryGetValue(path, out var original))
            {
                if (original.Hash is { } hash)
                {
                    sources.Add(new SourceFile(path, hash, () => objects.Get(hash)));
                }

                continue;
            }

            var full = Path.Combine(project.Root, path);
            sources.Add(new SourceFile(path, file.Hash, () => read.TryRemove(path, out var content) ? content : File.ReadAllBytes(full)));
        }

        return sources;
    }
}
