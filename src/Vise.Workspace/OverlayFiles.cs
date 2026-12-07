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

        Save();
    }

    /// <summary>Drops the layer's version of a path, so it reads from the live folder again; false when the layer never touched it.</summary>
    public bool Restore(string path)
    {
        var p = paths.Normalize(path);
        if (!state.Base.ContainsKey(p))
        {
            return false;
        }

        if (InLayer(Layer(p)))
        {
            File.Delete(Layer(p));
        }

        state.Deleted.Remove(p);
        Save();
        return true;
    }

    /// <summary>Hash of each changed path's base content, or null when the folder had no such file.</summary>
    public IReadOnlyDictionary<string, string?> BaseHashes => state.Base;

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
    public byte[]? LiveContent(string path) => baseFiles.FileExists(path) ? baseFiles.Read(path) : null;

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
}
