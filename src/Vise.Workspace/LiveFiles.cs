using System.Collections.Concurrent;

namespace Vise.Workspace;

/// <summary>A file of a live folder as a run sees it: path, content hash, and its content when asked.</summary>
public sealed record LiveFile(string Path, string Hash, Func<byte[]> Read);

/// <summary>
/// The files of a live folder through its tracker: only changed files are read and hashed. Where another run has a
/// build's changes applied (<paramref name="journal"/>), the originals stand in for them.
/// </summary>
public static class LiveFiles
{
    public static List<LiveFile> Scan(
        WorkingCopyTracker tracker, Func<string, bool> include, ObjectStore objects, AppliedChanges? journal = null)
    {
        var read = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        var scanned = tracker.Scan(onRead: (path, content) =>
        {
            if (include(path))
            {
                read[path] = content;
            }
        });
        var originals = journal is { Active: true } ? journal.Read().ToDictionary(c => c.Path, StringComparer.Ordinal) : [];
        var files = new List<LiveFile>();
        foreach (var (path, file) in scanned)
        {
            if (!include(path))
            {
                continue;
            }

            if (originals.TryGetValue(path, out var original))
            {
                if (original.Hash is { } hash)
                {
                    files.Add(new LiveFile(path, hash, () => objects.Get(hash)));
                }

                continue;
            }

            var full = System.IO.Path.Combine(tracker.Root, path);
            files.Add(new LiveFile(path, file.Hash, () => read.TryRemove(path, out var content) ? content : File.ReadAllBytes(full)));
        }

        // A file the other run's changes deleted for now is still the folder's.
        foreach (var (path, original) in originals)
        {
            if (original.Hash is { } hash && !scanned.ContainsKey(path) && include(path))
            {
                files.Add(new LiveFile(path, hash, () => objects.Get(hash)));
            }
        }

        return files;
    }
}
