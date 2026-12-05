using Vise.Abstractions.Work;

namespace Vise.Workspace;

/// <summary>A plain folder, read and written in place.</summary>
public sealed class DirectoryFiles(string root, WorkspacePaths paths) : IWorkspaceFiles
{
    public string Root { get; } = Path.GetFullPath(root);

    public string DisplayRoot => Root;

    public string Normalize(string? path) => paths.Normalize(path);

    public bool FileExists(string path) => File.Exists(Full(path));

    public bool DirectoryExists(string path) => Directory.Exists(Full(path));

    public byte[] Read(string path) => File.ReadAllBytes(Full(path));

    public IEnumerable<string> Files(string directory) =>
        Directory.Exists(Full(directory))
            ? DirectoryWalker.Files(Full(directory), paths.Hidden).Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            : [];

    public void Write(string path, byte[] content)
    {
        var full = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
    }

    public void Delete(string path) => File.Delete(Full(path));

    public string Full(string path) => Path.Combine(Root, paths.Normalize(path));
}
