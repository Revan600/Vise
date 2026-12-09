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
        if (all.Count <= 1)
        {
            return [];
        }

        var epoch = all[^1].BaseEpoch;
        var commits = new List<PublishedCommit>();
        if (epoch > 0)
        {
            // Pre-rebase snapshots carry blobs from an older base; publish starting from the first snapshot on the moved base.
            var first = 0;
            while (first < all.Count && all[first].BaseEpoch < epoch)
            {
                first++;
            }

            if (first >= all.Count)
            {
                return [];
            }

            var initial = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
            foreach (var (path, hash) in all[first].Changes)
            {
                initial[path] = hash is null ? null : objects.Get(hash);
            }

            if (initial.Count > 0)
            {
                commits.Add(new PublishedCommit(all[first].Message, initial));
            }

            AppendDiffCommits(all, first + 1, commits);
            return commits;
        }

        AppendDiffCommits(all, 1, commits);
        return commits;
    }

    private void AppendDiffCommits(IReadOnlyList<Snapshot> all, int startIndex, List<PublishedCommit> commits)
    {
        for (var i = startIndex; i < all.Count; i++)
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

            if (changes.Count > 0)
            {
                commits.Add(new PublishedCommit(all[i].Message, changes));
            }
        }
    }

    private string? State(SortedDictionary<string, string?> changes, string path) =>
        changes.TryGetValue(path, out var hash) ? hash : baseHashes.GetValueOrDefault(path);
}
