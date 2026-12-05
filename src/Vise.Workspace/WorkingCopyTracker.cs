using System.Text.Json;

namespace Vise.Workspace;

/// <summary>
/// The single source of truth for what changed in a working copy: files whose size or modification time moved since the
/// last scan are hashed again, the rest keep their hash. Snapshots and the code index read it.
/// </summary>
public sealed class WorkingCopyTracker(string root, IReadOnlyCollection<string> hiddenDirectories, string statePath)
{
    private Dictionary<string, TrackedFile>? known;

    public string Root { get; } = Path.GetFullPath(root);

    /// <param name="changedSince">Files modified at or after this moment are hashed again even when size and time look unchanged.</param>
    /// <param name="hashAll">Hash every file, trusting nothing remembered.</param>
    /// <param name="onRead">Receives the content of every file that was read for hashing.</param>
    public IReadOnlyDictionary<string, TrackedFile> Scan(DateTime? changedSince = null, bool hashAll = false, Action<string, byte[]>? onRead = null)
    {
        known ??= Load();
        var current = new Dictionary<string, TrackedFile>(StringComparer.Ordinal);
        foreach (var file in DirectoryWalker.Files(Root, hiddenDirectories))
        {
            var info = new FileInfo(file);
            var relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
            var modified = info.LastWriteTimeUtc;
            if (!hashAll
                && known.TryGetValue(relative, out var previous)
                && previous.Size == info.Length && previous.ModifiedUtc == modified
                && (changedSince is null || modified < changedSince))
            {
                current[relative] = previous;
                continue;
            }

            var content = File.ReadAllBytes(file);
            onRead?.Invoke(relative, content);
            current[relative] = new TrackedFile(ContentHash.Of(content), info.Length, modified);
        }

        known = current;
        Save(current);
        return current;
    }

    private Dictionary<string, TrackedFile> Load() =>
        File.Exists(statePath)
            ? JsonSerializer.Deserialize(File.ReadAllText(statePath), TrackerJsonContext.Default.DictionaryStringTrackedFile) ?? []
            : [];

    private void Save(Dictionary<string, TrackedFile> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        File.WriteAllText(statePath, JsonSerializer.Serialize(state, TrackerJsonContext.Default.DictionaryStringTrackedFile));
    }
}
