using Vise.Abstractions.Work;

namespace Vise.Workspace;

/// <summary>
/// A workspace with some files taken out of sight: a blind reviewer never sees the brief, even when it lives in the
/// workspace. A path is compared as the workspace names it, and without regard to case where the file system ignores case.
/// </summary>
public sealed class HiddenFiles(IWorkspaceFiles inner, IReadOnlySet<string> hidden) : IWorkspaceFiles
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    // A path the workspace refuses anyway (a brief under .vise/) is out of sight already.
    private readonly HashSet<string> names = new(hidden.Select(p => Normalized(inner, p)).OfType<string>(), PathComparer);

    private static string? Normalized(IWorkspaceFiles files, string path)
    {
        try
        {
            return files.Normalize(path);
        }
        catch (Abstractions.Tools.ToolInputException)
        {
            return null;
        }
    }

    public string DisplayRoot => inner.DisplayRoot;

    public string Normalize(string? path) => inner.Normalize(path);

    public bool FileExists(string path) => !Hidden(path) && inner.FileExists(path);

    public bool DirectoryExists(string path) => inner.DirectoryExists(path);

    public byte[] Read(string path) => Hidden(path) ? throw new FileNotFoundException($"no file {inner.Normalize(path)}") : inner.Read(path);

    public IEnumerable<string> Files(string directory) => inner.Files(directory).Where(f => !Hidden(f));

    public void Write(string path, byte[] content) => inner.Write(path, content);

    public void Delete(string path) => inner.Delete(path);

    public bool Hidden(string path) => names.Contains(inner.Normalize(path)) || inner.Hidden(path);
}
