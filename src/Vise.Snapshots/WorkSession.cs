using Vise.Abstractions.IO;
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

    /// <summary>Optional hook invoked after <see cref="MergeOntoLatestBaseAsync"/> to log notes or advance session base metadata.</summary>
    public Func<MergedWork, CancellationToken, Task>? AfterMergeAsync { get; set; }

    /// <summary>Opens the session at its base the first time.</summary>
    public void EnsureBase()
    {
        if (snapshots.Latest is null)
        {
            snapshots.Add(BaseMessage, new SortedDictionary<string, string?>(StringComparer.Ordinal), overlay.BaseEpoch);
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
        overlay.Conflicts.Count > 0
            ? throw new InvalidOperationException($"cannot snapshot while merge conflicts remain in: {string.Join(", ", overlay.Conflicts)}")
            : SnapshotIfChanged(message) ?? throw new InvalidOperationException("nothing changed since the last snapshot");

    public IReadOnlyDictionary<string, byte[]?> PendingChanges() =>
        overlay.Changes().ToDictionary(c => c.Key, c => c.Value is null ? null : objects.Get(c.Value), StringComparer.Ordinal);

    // A file the work never touched is recorded nowhere: its base is the workspace's file as it is.
    public byte[]? BaseContent(string path) =>
        overlay.BaseHashes.TryGetValue(path, out var hash) ? hash is null ? null : objects.Get(hash) : overlay.LiveContent(path);

    public MergedWork MergeOntoLatestBase()
    {
        var changes = PendingChanges();
        var rebased = new List<string>();
        var conflicts = new SortedSet<string>(overlay.Conflicts, StringComparer.Ordinal);
        foreach (var path in overlay.BaseDrift())
        {
            // Never stack nested conflict markers on a file that still has an unresolved conflict.
            if (conflicts.Contains(path))
            {
                continue;
            }

            if (!changes.ContainsKey(path))
            {
                overlay.SyncUnchangedBase(path);
                continue;
            }

            var live = overlay.LiveContent(path);
            var liveHash = live is null ? null : objects.Put(live);
            var merged = FileMerge.Merge(BaseContent(path), changes[path], live, oursLabel: "your changes", theirsLabel: "workspace");
            if (merged.Conflict)
            {
                overlay.Rebase(path, liveHash, merged.HasMarkers ? merged.Content : changes[path], conflict: true);
                conflicts.Add(path);
                continue;
            }

            overlay.Rebase(path, liveHash, merged.Content, conflict: false);
            rebased.Add(path);
        }

        // Once all conflicts are clear and the recorded base has moved past the last snapshot, record a clean
        // snapshot at the new base epoch so publish never replays stale pre-rebase blobs.
        var snapshotted = false;
        if (conflicts.Count == 0 && snapshots.Latest is { Id: > 0 } latest && latest.BaseEpoch < overlay.BaseEpoch)
        {
            snapshots.Add(latest.Message, overlay.Changes(), overlay.BaseEpoch);
            snapshotted = true;
        }

        if ((rebased.Count > 0 || conflicts.Count > 0 || snapshotted) && DiffFile is { } file)
        {
            AtomicFile.WriteText(file, Diff());
        }

        return new MergedWork(PendingChanges(), [.. conflicts], rebased);
    }

    public async Task<MergedWork> MergeOntoLatestBaseAsync(CancellationToken cancellationToken)
    {
        var result = MergeOntoLatestBase();
        if (AfterMergeAsync is not null)
        {
            await AfterMergeAsync(result, cancellationToken);
        }

        return result;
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
        if (overlay.Conflicts.Count > 0)
        {
            return null;
        }

        var latest = snapshots.Latest ?? throw new InvalidOperationException("the session has no base snapshot");
        var previous = latest.Changes;
        var current = overlay.Changes();
        var changed = previous.Keys.Union(current.Keys, StringComparer.Ordinal)
            .Where(p => previous.GetValueOrDefault(p) != current.GetValueOrDefault(p) || previous.ContainsKey(p) != current.ContainsKey(p))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (changed.Count == 0 && (latest.BaseEpoch == overlay.BaseEpoch || latest.Id == 0))
        {
            return null;
        }

        var summary = new SnapshotSummary(snapshots.Add(message, current, overlay.BaseEpoch).Id, message, changed);
        if (DiffFile is { } file)
        {
            AtomicFile.WriteText(file, Diff());
        }

        return summary;
    }
}
