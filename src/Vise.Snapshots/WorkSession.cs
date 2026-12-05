using System.Text;
using Vise.Abstractions.Work;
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
            if (path is not null && p != path)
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

    /// <summary>Records the work when it changed since the last snapshot; null when it did not.</summary>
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

        return new SnapshotSummary(snapshots.Add(message, current).Id, message, changed);
    }
}
