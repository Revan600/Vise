using System.Text.Json;

namespace Vise.Snapshots.Store;

/// <summary>The snapshots of one session, one JSON file each.</summary>
public sealed class SnapshotStore(string directory, TimeProvider time)
{
    public Snapshot? Base => File.Exists(PathOf(0)) ? Load(0) : null;

    public Snapshot? Latest => Ids().Select(Load).LastOrDefault();

    public Snapshot Load(int id) =>
        JsonSerializer.Deserialize(File.ReadAllText(PathOf(id)), SnapshotJsonContext.Default.Snapshot)
        ?? throw new InvalidDataException($"snapshot {id} is empty");

    public IReadOnlyList<Snapshot> All() => [.. Ids().Select(Load)];

    public Snapshot Add(string message, SortedDictionary<string, string> files)
    {
        var parent = Latest;
        var snapshot = new Snapshot(parent is null ? 0 : parent.Id + 1, parent?.Id, message, time.GetUtcNow(), files);
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(snapshot.Id), JsonSerializer.Serialize(snapshot, SnapshotJsonContext.Default.Snapshot));
        return snapshot;
    }

    private IEnumerable<int> Ids() =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.json").Select(f => int.Parse(Path.GetFileNameWithoutExtension(f))).Order()
            : [];

    private string PathOf(int id) => Path.Combine(directory, $"{id}.json");
}
