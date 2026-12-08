using Vise.Abstractions.IO;

namespace Vise.Workspace;

/// <summary>
/// The single source of truth for what changed in a working copy: files whose size or modification time moved since the
/// last scan are hashed again, the rest keep their hash. Snapshots and the code index read it.
/// </summary>
public sealed class WorkingCopyTracker(
    string root, IReadOnlyCollection<string> hiddenDirectories, string statePath, Func<string, bool>? skipPath = null)
{
    private Dictionary<string, TrackedFile>? known;

    public string Root { get; } = Path.GetFullPath(root);

    /// <param name="changedSince">Files modified at or after this moment are hashed again even when size and time look unchanged.</param>
    /// <param name="hashAll">Hash every file, trusting nothing remembered.</param>
    /// <param name="onRead">Receives the content of every file that was read for hashing.</param>
    /// <param name="include">When set, only matching relative paths are inspected and hashed.</param>
    public IReadOnlyDictionary<string, TrackedFile> Scan(
        DateTime? changedSince = null, bool hashAll = false, Action<string, byte[]>? onRead = null, Func<string, bool>? include = null)
    {
        known ??= Load();
        var current = new Dictionary<string, TrackedFile>(StringComparer.Ordinal);
        foreach (var file in DirectoryWalker.Files(Root, hiddenDirectories, skipPath))
        {
            var relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
            if (include is not null && !include(relative))
            {
                continue;
            }

            long size;
            DateTime modified;
            try
            {
                var info = new FileInfo(file);
                size = info.Length;
                modified = info.LastWriteTimeUtc;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (!hashAll
                && known.TryGetValue(relative, out var previous)
                && previous.Size == size && previous.ModifiedUtc == modified
                && (changedSince is null || modified < changedSince))
            {
                current[relative] = previous;
                continue;
            }

            byte[] content;
            try
            {
                content = ReadShared(file);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A file held exclusively by a concurrent build or tool: keep its last known hash if any, rather than aborting the scan.
                if (known.TryGetValue(relative, out var cached))
                {
                    current[relative] = cached;
                }

                continue;
            }

            onRead?.Invoke(relative, content);
            current[relative] = new TrackedFile(ContentHash.Of(content), size, modified);
        }

        known = current;
        Save(current);
        return current;
    }

    internal static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var buffer = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, int.MaxValue) : 0);
        stream.CopyTo(buffer);
        return buffer.ToArray();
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
            // Delete sharing: another run may replace tracker.bin while this one reads it.
            using var stream = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            using var reader = new BinaryReader(stream);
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
        catch (Exception e) when (e is EndOfStreamException or FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            state.Clear();
        }

        return state;
    }

    private void Save(Dictionary<string, TrackedFile> state)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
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

        try
        {
            AtomicFile.Write(statePath, buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // tracker.bin is a shared speed cache: if several runs replace it at the same instant, another run is writing it.
        }
    }
}
