using Vise.Abstractions.Vcs;
using Vise.Snapshots.Store;
using Vise.Workspace;

namespace Vise.Snapshots;

/// <summary>Turns a session's snapshots into commits: each one carries what changed since the previous snapshot.</summary>
/// <param name="baseHashes">Base content of every path the work touched; a path that went back to its base gets it again.</param>
public sealed class SnapshotPublisher(SnapshotStore snapshots, ObjectStore objects, IReadOnlyDictionary<string, string?> baseHashes)
{
    public IReadOnlyList<PublishedCommit> Commits()
    {
        var all = snapshots.All();
        var commits = new List<PublishedCommit>();
        for (var i = 1; i < all.Count; i++)
        {
            var before = all[i - 1].Changes;
            var after = all[i].Changes;
            var changes = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
            foreach (var path in before.Keys.Union(after.Keys, StringComparer.Ordinal))
            {
                var was = State(before, path);
                var now = State(after, path);
                if (was != now)
                {
                    changes[path] = now is null ? null : objects.Get(now);
                }
            }

            commits.Add(new PublishedCommit(all[i].Message, changes));
        }

        return commits;
    }

    private string? State(SortedDictionary<string, string?> changes, string path) =>
        changes.TryGetValue(path, out var hash) ? hash : baseHashes.GetValueOrDefault(path);
}
