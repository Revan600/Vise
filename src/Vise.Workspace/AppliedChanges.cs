using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vise.Workspace;

/// <param name="Hash">The original content, or null when the file did not exist.</param>
public sealed record AppliedChange(string Path, string? Hash, bool ReadOnly);

/// <summary>
/// The journal of changes applied to a folder for a build: written before the folder is touched, removed once it is put
/// back. While it exists, readers of the folder see the originals it records instead of a build's temporary changes.
/// </summary>
public sealed class AppliedChanges(string journalPath, ObjectStore objects)
{
    public string JournalPath { get; } = journalPath;

    public bool Active => File.Exists(JournalPath);

    public IReadOnlyList<AppliedChange> Read()
    {
        try
        {
            return File.Exists(JournalPath)
                ? JsonSerializer.Deserialize(File.ReadAllText(JournalPath), AppliedChangesJsonContext.Default.ListAppliedChange) ?? []
                : [];
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    public void Write(IReadOnlyList<AppliedChange> changes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(JournalPath)!);
        File.WriteAllText(JournalPath, JsonSerializer.Serialize(changes.ToList(), AppliedChangesJsonContext.Default.ListAppliedChange));
    }

    public void Clear() => File.Delete(JournalPath);

    /// <summary>The original state of a path while changes are applied: found and its content, or null when the journal does not name it.</summary>
    public (bool Exists, byte[]? Content)? Original(string path)
    {
        var entry = Read().FirstOrDefault(c => c.Path == path);
        return entry is null ? null : (entry.Hash is not null, entry.Hash is null ? null : objects.Get(entry.Hash));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<AppliedChange>))]
internal sealed partial class AppliedChangesJsonContext : JsonSerializerContext;
