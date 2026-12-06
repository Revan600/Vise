using Vise.Abstractions.Work;

namespace Vise.Workspace;

/// <summary>A workspace with some files taken out of sight: a blind reviewer never sees the brief, even when it lives in the workspace.</summary>
public sealed class HiddenFiles(IWorkspaceFiles inner, IReadOnlySet<string> hidden) : IWorkspaceFiles
{
    public string DisplayRoot => inner.DisplayRoot;

    public string Normalize(string? path) => inner.Normalize(path);

    public bool FileExists(string path) => !hidden.Contains(path) && inner.FileExists(path);

    public bool DirectoryExists(string path) => inner.DirectoryExists(path);

    public byte[] Read(string path) => hidden.Contains(path) ? throw new FileNotFoundException($"no file {path}") : inner.Read(path);

    public IEnumerable<string> Files(string directory) => inner.Files(directory).Where(f => !hidden.Contains(f));

    public void Write(string path, byte[] content) => inner.Write(path, content);

    public void Delete(string path) => inner.Delete(path);
}
