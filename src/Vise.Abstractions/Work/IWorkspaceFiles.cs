namespace Vise.Abstractions.Work;

/// <summary>
/// The files an agent sees, by workspace-relative path with forward slashes ("" is the root). Tools never touch the disk
/// directly, so a workspace may be a plain folder or a layer of changes over a folder nobody copies.
/// </summary>
public interface IWorkspaceFiles
{
    /// <summary>Where the files are, for messages only.</summary>
    string DisplayRoot { get; }

    /// <summary>The workspace-relative form of a path the agent gave; refuses escapes and hidden folders.</summary>
    string Normalize(string? path);

    bool FileExists(string path);

    bool DirectoryExists(string path);

    byte[] Read(string path);

    /// <summary>Every file under a folder, recursively.</summary>
    IEnumerable<string> Files(string directory);

    void Write(string path, byte[] content);

    void Delete(string path);
}
