using Vise.Abstractions.IO;
using System.Text.Json;
using Vise.Abstractions.Work;

namespace Vise.Workspace;

/// <summary>
/// An agent's private layer over a live folder that is never copied: reads fall through to the folder, writes and
/// deletions stay in the layer. The first time a path is changed, its content in the folder is kept as the base, so
/// the work can be diffed and published even if the folder moves on meanwhile.
/// </summary>
public sealed class OverlayFiles : IWorkspaceFiles
{
    /// <summary>Opening marker written into a text file when rebasing onto a moved workspace conflicts.</summary>
    public const string ConflictStart = "<<<<<<< your changes";

    /// <summary>Closing marker written into a text file when rebasing onto a moved workspace conflicts.</summary>
    public const string ConflictEnd = ">>>>>>> workspace";

    private readonly DirectoryFiles baseFiles;
    private readonly WorkspacePaths paths;
    private readonly ObjectStore objects;
    private readonly string layerRoot;
    private readonly string statePath;
    private readonly OverlayState state;

    public OverlayFiles(string baseRoot, WorkspacePaths paths, string overlayDirectory, ObjectStore objects, AppliedChanges? applied = null)
    {
        this.paths = paths;
        this.objects = objects;
        baseFiles = new DirectoryFiles(baseRoot, paths, applied);
        layerRoot = Path.Combine(overlayDirectory, "files");
        statePath = Path.Combine(overlayDirectory, "state.json");
        state = File.Exists(statePath)
            ? JsonSerializer.Deserialize(File.ReadAllText(statePath), OverlayJsonContext.Default.OverlayState) ?? new()
            : new();
    }

    /// <summary>The live workspace folder underneath this overlay, bypassing any layered edits or deletions.</summary>
    public IWorkspaceFiles LiveFiles => baseFiles;

    public string DisplayRoot => baseFiles.Root;

    public string Normalize(string? path) => paths.Normalize(path);

    public bool FileExists(string path)
    {
        var p = paths.Normalize(path);
        return !state.Deleted.Contains(p) && (InLayer(Layer(p)) || baseFiles.FileExists(p));
    }

    public bool Hidden(string path) => false;

    public bool DirectoryExists(string path)
    {
        var p = paths.Normalize(path);
        return baseFiles.DirectoryExists(p) || Directory.Exists(Layer(p));
    }

    public byte[] Read(string path)
    {
        var p = paths.Normalize(path);
        if (state.Deleted.Contains(p))
        {
            throw new FileNotFoundException($"no file {p}");
        }

        return InLayer(Layer(p)) ? File.ReadAllBytes(Layer(p)) : baseFiles.Read(p);
    }

    public IEnumerable<string> Files(string directory)
    {
        var p = paths.Normalize(directory);
        var layerDirectory = Layer(p);
        var layered = Directory.Exists(layerDirectory)
            ? DirectoryWalker.Files(layerDirectory, paths.Hidden).Select(f => Path.GetRelativePath(layerRoot, f).Replace('\\', '/'))
            : [];
        return baseFiles.Files(p).Concat(layered).Distinct(StringComparer.Ordinal).Where(f => !state.Deleted.Contains(f));
    }

    public void Write(string path, byte[] content)
    {
        var p = paths.Normalize(path);
        // The base is on record before the layer holds the file: a crash between them leaves no change unlisted.
        if (KeepBase(p))
        {
            Save();
        }

        AtomicFile.Write(Layer(p), content);
        state.Deleted.Remove(p);
        if (state.Conflicts.Contains(p) && !HasConflictMarkers(content))
        {
            state.Conflicts.Remove(p);
        }

        Save();
    }

    public void Delete(string path)
    {
        var p = paths.Normalize(path);
        if (KeepBase(p))
        {
            Save();
        }

        if (InLayer(Layer(p)))
        {
            File.Delete(Layer(p));
        }

        if (baseFiles.FileExists(p))
        {
            state.Deleted.Add(p);
        }

        state.Conflicts.Remove(p);
        Save();
    }

    /// <summary>Drops the layer's version of a path, so it reads from the live folder again; false when the layer never touched it.</summary>
    public bool Restore(string path)
    {
        var p = paths.Normalize(path);
        if (!state.Base.TryGetValue(p, out var previous))
        {
            return false;
        }

        if (InLayer(Layer(p)))
        {
            File.Delete(Layer(p));
        }

        state.Deleted.Remove(p);
        state.Conflicts.Remove(p);
        var liveHash = baseFiles.FileExists(p) ? objects.Put(baseFiles.Read(p)) : null;
        if (previous != liveHash)
        {
            state.Base[p] = liveHash;
            state.BaseEpoch++;
        }

        Save();
        return true;
    }

    /// <summary>Hash of each changed path's base content, or null when the folder had no such file.</summary>
    public IReadOnlyDictionary<string, string?> BaseHashes => state.Base;

    /// <summary>Paths that still hold unresolved merge conflicts after rebasing onto a moved workspace.</summary>
    public IReadOnlySet<string> Conflicts => state.Conflicts;

    /// <summary>Monotonically increasing counter bumped whenever recorded bases advance onto a newer workspace version.</summary>
    public int BaseEpoch => state.BaseEpoch;

    /// <summary>Advances a drifted file's recorded base to <paramref name="newBaseHash"/> and stores its merged (or conflict-marked) content.</summary>
    public void Rebase(string path, string? newBaseHash, byte[]? mergedContent, bool conflict)
    {
        var p = paths.Normalize(path);
        var baseChanged = !state.Base.TryGetValue(p, out var previous) || previous != newBaseHash;
        state.Base[p] = newBaseHash;
        if (baseChanged)
        {
            state.BaseEpoch++;
        }

        var mergedHash = mergedContent is null ? null : ContentHash.Of(mergedContent);
        if (!conflict && mergedHash == newBaseHash)
        {
            if (InLayer(Layer(p)))
            {
                File.Delete(Layer(p));
            }

            state.Deleted.Remove(p);
            state.Conflicts.Remove(p);
        }
        else if (mergedContent is null)
        {
            if (InLayer(Layer(p)))
            {
                File.Delete(Layer(p));
            }

            if (newBaseHash is not null)
            {
                state.Deleted.Add(p);
            }
            else
            {
                state.Deleted.Remove(p);
            }

            if (conflict)
            {
                state.Conflicts.Add(p);
            }
            else
            {
                state.Conflicts.Remove(p);
            }
        }
        else
        {
            AtomicFile.Write(Layer(p), mergedContent);
            state.Deleted.Remove(p);
            if (conflict)
            {
                state.Conflicts.Add(p);
            }
            else
            {
                state.Conflicts.Remove(p);
            }
        }

        Save();
    }

    /// <summary>Advances the recorded base of a previously touched path that currently has no layered change.</summary>
    public void SyncUnchangedBase(string path)
    {
        var p = paths.Normalize(path);
        if (!state.Base.TryGetValue(p, out var previous) || state.Deleted.Contains(p) || InLayer(Layer(p)))
        {
            return;
        }

        var liveHash = baseFiles.FileExists(p) ? objects.Put(baseFiles.Read(p)) : null;
        if (previous == liveHash)
        {
            return;
        }

        state.Base[p] = liveHash;
        state.BaseEpoch++;
        Save();
    }

    /// <summary>The work: every path whose content differs from its kept base, with its content hash or null when deleted.</summary>
    public SortedDictionary<string, string?> Changes()
    {
        var changes = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, baseHash) in state.Base)
        {
            string? current = null;
            if (!state.Deleted.Contains(path))
            {
                current = InLayer(Layer(path)) ? objects.Put(File.ReadAllBytes(Layer(path))) : baseHash;
            }

            if (current != baseHash)
            {
                changes[path] = current;
            }
        }

        return changes;
    }

    /// <summary>Changed paths whose file in the live folder no longer matches the kept base.</summary>
    public IReadOnlyList<string> BaseDrift() =>
        [.. state.Base.Where(b => (baseFiles.FileExists(b.Key) ? ContentHash.Of(baseFiles.Read(b.Key)) : null) != b.Value).Select(b => b.Key).Order(StringComparer.Ordinal)];

    /// <summary>What the live folder holds for a path now, past the layer; null when it has no such file.</summary>
    public byte[]? LiveContent(string path)
    {
        var p = paths.Normalize(path);
        return baseFiles.FileExists(p) ? baseFiles.Read(p) : null;
    }

    private static bool HasConflictMarkers(byte[] content)
    {
        if (BinaryContent.Is(content))
        {
            return false;
        }

        var text = TextBytes.Decode(content);
        return text.Contains(ConflictStart, StringComparison.Ordinal) && text.Contains(ConflictEnd, StringComparison.Ordinal);
    }

    // True when the path's base was not kept before.
    private bool KeepBase(string path)
    {
        if (state.Base.ContainsKey(path))
        {
            return false;
        }

        state.Base[path] = baseFiles.FileExists(path) ? objects.Put(baseFiles.Read(path)) : null;
        return true;
    }

    private string Layer(string path) => Path.Combine(layerRoot, path);

    // The layer's own copy of the path, spelled exactly so.
    private bool InLayer(string full) => ExactPath.FileExists(layerRoot, full);

    private void Save()
    {
        AtomicFile.WriteText(statePath, JsonSerializer.Serialize(state, OverlayJsonContext.Default.OverlayState));
    }
}

public sealed class OverlayState
{
    public SortedDictionary<string, string?> Base { get; set; } = new(StringComparer.Ordinal);

    public SortedSet<string> Deleted { get; set; } = new(StringComparer.Ordinal);

    public SortedSet<string> Conflicts { get; set; } = new(StringComparer.Ordinal);

    public int BaseEpoch { get; set; }
}
