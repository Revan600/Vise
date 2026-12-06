using System.Text;
using Vise.Abstractions.Work;
using Vise.Snapshots.Merge;
using Vise.Snapshots.Store;
using Vise.Workspace;

namespace Vise.Snapshots;

/// <summary>One agent's work: its layer of changes over the live workspace, and the snapshots it takes.</summary>
/// <param name="handlers">Tried in order; the first that can diff a file shows its diff.</param>
public sealed class WorkSession(OverlayFiles overlay, ObjectStore objects, SnapshotStore snapshots, IReadOnlyList<IDiffHandler> handlers)
    : IWorkChanges
{
    public const string BaseMessage = "base";

    public OverlayFiles Files => overlay;

    /// <summary>Where the work's diff is written at every snapshot, for readers outside the run; null writes none.</summary>
    public string? DiffFile { get; init; }

    /// <summary>Opens the session at its base the first time.</summary>
    public void EnsureBase()
    {
        if (snapshots.Latest is null)
        {
            snapshots.Add(BaseMessage, new SortedDictionary<string, string?>(StringComparer.Ordinal));
        }
    }

    public string Diff(string? path = null)
    {
        var text = new StringBuilder();
        foreach (var (p, after) in overlay.Changes())
        {
            if (path is { Length: > 0 } && p != path && !p.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal))
            {
                continue;
            }

            var before = overlay.BaseHashes[p];
            var beforeBytes = before is null ? null : objects.Get(before);
            var afterBytes = after is null ? null : objects.Get(after);
            text.Append(handlers.First(h => h.CanDiff(p, beforeBytes, afterBytes)).Diff(p, beforeBytes, afterBytes));
        }

        return text.ToString();
    }

    public SnapshotSummary Snapshot(string message) =>
        SnapshotIfChanged(message) ?? throw new InvalidOperationException("nothing changed since the last snapshot");

    public IReadOnlyDictionary<string, byte[]?> PendingChanges() =>
        overlay.Changes().ToDictionary(c => c.Key, c => c.Value is null ? null : objects.Get(c.Value), StringComparer.Ordinal);

    // A file the work never touched is recorded nowhere: its base is the workspace's file as it is.
    public byte[]? BaseContent(string path) =>
        overlay.BaseHashes.TryGetValue(path, out var hash) ? hash is null ? null : objects.Get(hash) : overlay.LiveContent(path);

    public MergedWork MergeOntoLatestBase()
    {
        var changes = new Dictionary<string, byte[]?>(PendingChanges(), StringComparer.Ordinal);
        var conflicts = new List<string>();
        foreach (var path in overlay.BaseDrift().Where(changes.ContainsKey))
        {
            var merged = FileMerge.Merge(BaseContent(path), changes[path], overlay.LiveContent(path));
            if (merged.Conflict)
            {
                conflicts.Add(path);
                continue;
            }

            changes[path] = merged.Content;
        }

        return new MergedWork(changes, conflicts);
    }

    /// <summary>Records the work when it changed since the last snapshot; null when it did not.</summary>
    public bool Restore(string path) => overlay.Restore(path);

    public bool RestoreToSnapshot(string path)
    {
        var recorded = (snapshots.Latest ?? throw new InvalidOperationException("the session has no base snapshot")).Changes;
        var now = overlay.Changes();
        if (recorded.ContainsKey(path) == now.ContainsKey(path) && recorded.GetValueOrDefault(path) == now.GetValueOrDefault(path))
        {
            return false;
        }

        if (!recorded.TryGetValue(path, out var hash))
        {
            return overlay.Restore(path);
        }

        if (hash is null)
        {
            overlay.Delete(path);
        }
        else
        {
            overlay.Write(path, objects.Get(hash));
        }

        return true;
    }

    public void Adopt(IReadOnlyDictionary<string, byte[]?> files)
    {
        foreach (var (path, content) in files)
        {
            if (content is null)
            {
                overlay.Delete(path);
            }
            else
            {
                overlay.Write(path, content);
            }
        }
    }

    public SnapshotSummary? SnapshotIfChanged(string message)
    {
        var previous = (snapshots.Latest ?? throw new InvalidOperationException("the session has no base snapshot")).Changes;
        var current = overlay.Changes();
        var changed = previous.Keys.Union(current.Keys, StringComparer.Ordinal)
            .Where(p => previous.GetValueOrDefault(p) != current.GetValueOrDefault(p) || previous.ContainsKey(p) != current.ContainsKey(p))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (changed.Count == 0)
        {
            return null;
        }

        var summary = new SnapshotSummary(snapshots.Add(message, current).Id, message, changed);
        if (DiffFile is { } file)
        {
            var temp = $"{file}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temp, Diff());
            File.Move(temp, file, overwrite: true);
        }

        return summary;
    }
}
