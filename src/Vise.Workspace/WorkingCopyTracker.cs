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

    private const int FormatVersion = 1;
    private static readonly byte[] Magic = "VTRK"u8.ToArray();

    // Binary: read and written on every scan of trees with tens of thousands of files.
    private Dictionary<string, TrackedFile> Load()
    {
        var state = new Dictionary<string, TrackedFile>(StringComparer.Ordinal);
        if (!File.Exists(statePath))
        {
            return state;
        }

        try
        {
            using var reader = new BinaryReader(File.OpenRead(statePath));
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || reader.ReadInt32() != FormatVersion)
            {
                return state;
            }

            for (var count = reader.ReadInt32(); count > 0; count--)
            {
                var path = reader.ReadString();
                state[path] = new TrackedFile(reader.ReadString(), reader.ReadInt64(), new DateTime(reader.ReadInt64(), DateTimeKind.Utc));
            }
        }
        catch (EndOfStreamException)
        {
            state.Clear();
        }

        return state;
    }

    private void Save(Dictionary<string, TrackedFile> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        var temporary = $"{statePath}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp";
        using (var writer = new BinaryWriter(File.Create(temporary)))
        {
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(state.Count);
            foreach (var (path, file) in state)
            {
                writer.Write(path);
                writer.Write(file.Hash);
                writer.Write(file.Size);
                writer.Write(file.ModifiedUtc.Ticks);
            }
        }

        File.Move(temporary, statePath, overwrite: true);
    }
}
