using Vise.Abstractions.Vcs;
using Vise.Snapshots.Store;

namespace Vise.Snapshots;

/// <summary>Turns a session's snapshots into commits: each one carries what changed since the previous snapshot.</summary>
public sealed class SnapshotPublisher(SnapshotStore snapshots, ObjectStore objects)
{
    public IReadOnlyList<PublishedCommit> Commits()
    {
        var all = snapshots.All();
        var commits = new List<PublishedCommit>();
        for (var i = 1; i < all.Count; i++)
        {
            var before = all[i - 1].Files;
            var after = all[i].Files;
            var changes = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
            foreach (var path in before.Keys.Union(after.Keys, StringComparer.Ordinal))
            {
                var was = before.GetValueOrDefault(path);
                var now = after.GetValueOrDefault(path);
                if (was != now)
                {
                    changes[path] = now is null ? null : objects.Get(now);
                }
            }

            commits.Add(new PublishedCommit(all[i].Message, changes));
        }

        return commits;
    }
}
