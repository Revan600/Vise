using System.Text;
using Vise.Abstractions.Work;
using Vise.Snapshots.Store;
using Vise.Workspace;

namespace Vise.Snapshots;

/// <summary>One agent's work: its working copy against the base snapshot, and the snapshots it takes.</summary>
/// <param name="handlers">Tried in order; the first that handles a file shows its diff.</param>
public sealed class WorkSession(WorkingCopyTracker tracker, ObjectStore objects, SnapshotStore snapshots, IReadOnlyList<IDiffHandler> handlers)
    : IWorkChanges
{
    public string Root => tracker.Root;

    public Snapshot Base => snapshots.Base ?? throw new InvalidOperationException("the session has no base snapshot");

    /// <summary>Records the freshly materialized working copy as snapshot 0.</summary>
    public Snapshot CreateBase(string message)
    {
        if (snapshots.Latest is not null)
        {
            throw new InvalidOperationException("the session already has a base");
        }

        return snapshots.Add(message, Manifest(hashAll: true));
    }

    public string Diff(string? path = null)
    {
        var baseFiles = Base.Files;
        var current = Scan(hashAll: false);
        var paths = baseFiles.Keys.Union(current.Keys, StringComparer.Ordinal)
            .Where(p => path is null || p == path)
            .Order(StringComparer.Ordinal);
        var text = new StringBuilder();
        foreach (var p in paths)
        {
            var before = baseFiles.GetValueOrDefault(p);
            var after = current.GetValueOrDefault(p)?.Hash;
            if (before == after)
            {
                continue;
            }

            var beforeBytes = before is null ? null : objects.Get(before);
            var afterBytes = after is null ? null : objects.Get(after);
            text.Append(handlers.First(h => h.CanDiff(p, beforeBytes, afterBytes)).Diff(p, beforeBytes, afterBytes));
        }

        return text.ToString();
    }

    public SnapshotSummary Snapshot(string message) =>
        SnapshotIfChanged(message) ?? throw new InvalidOperationException("nothing changed since the last snapshot");

    /// <summary>Records the working copy when it changed since the last snapshot; null when it did not.</summary>
    public SnapshotSummary? SnapshotIfChanged(string message)
    {
        var previous = snapshots.Latest ?? throw new InvalidOperationException("the session has no base snapshot");
        var files = Manifest(hashAll: false);
        var changed = previous.Files.Keys.Union(files.Keys, StringComparer.Ordinal)
            .Where(p => previous.Files.GetValueOrDefault(p) != files.GetValueOrDefault(p))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (changed.Count == 0)
        {
            return null;
        }

        var snapshot = snapshots.Add(message, files);
        return new SnapshotSummary(snapshot.Id, message, changed);
    }

    private SortedDictionary<string, string> Manifest(bool hashAll)
    {
        var state = Scan(hashAll);
        var manifest = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, file) in state)
        {
            manifest[path] = file.Hash;
        }

        return manifest;
    }

    // Every scan stores what it read, so a hash the tracker remembers always has its content in the store.
    private IReadOnlyDictionary<string, TrackedFile> Scan(bool hashAll) =>
        tracker.Scan(hashAll: hashAll, onRead: (_, content) => objects.Put(content));
}
