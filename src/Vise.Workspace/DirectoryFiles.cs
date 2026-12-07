using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Workspace;

/// <summary>A plain folder, read and written in place.</summary>
/// <param name="applied">
/// Changes a build may have applied to this folder; while they are applied, reads see the originals, so one agent's build
/// never shows through to another agent reading the same folder.
/// </param>
public sealed class DirectoryFiles(string root, WorkspacePaths paths, AppliedChanges? applied = null) : IWorkspaceFiles
{
    public string Root { get; } = Path.GetFullPath(root);

    public string DisplayRoot => Root;

    public string Normalize(string? path) => paths.Normalize(path);

    public bool FileExists(string path) => Original(path) is { } original ? original.Exists : ExactPath.FileExists(Root, Full(path));

    public bool DirectoryExists(string path) => Directory.Exists(Full(path));

    public bool Hidden(string path) => false;

    public byte[] Read(string path) =>
        Original(path) is { } original
            ? original.Content ?? throw new FileNotFoundException($"no file {paths.Normalize(path)}")
            : ExactPath.Spelled(Root, Full(path)) ? File.ReadAllBytes(Full(path)) : throw new FileNotFoundException($"no file {paths.Normalize(path)}");

    public IEnumerable<string> Files(string directory)
    {
        var onDisk = Directory.Exists(Full(directory))
            ? DirectoryWalker.Files(Full(directory), paths.Hidden).Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            : [];
        if (applied is not { Active: true })
        {
            return onDisk;
        }

        var prefix = paths.Normalize(directory) is { Length: > 0 } d ? d + "/" : "";
        var journal = applied.Read().Where(c => c.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var addedByBuild = journal.Where(c => c.Hash is null).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        var removedByBuild = journal.Where(c => c.Hash is not null).Select(c => c.Path);
        return onDisk.Where(f => !addedByBuild.Contains(f)).Union(removedByBuild, StringComparer.Ordinal);
    }

    public void Write(string path, byte[] content)
    {
        var full = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
    }

    public void Delete(string path) => File.Delete(Full(path));

    public string Full(string path)
    {
        var relative = paths.Normalize(path);
        var full = Path.Combine(Root, relative);
        // Every part below the root is a plain file or folder: a link, even one whose target is gone (a write would make the
        // target), could lead out of the workspace.
        for (var probe = full; probe.Length > Root.Length; probe = Path.GetDirectoryName(probe)!)
        {
            FileSystemInfo entry = Directory.Exists(probe) ? new DirectoryInfo(probe) : new FileInfo(probe);
            if (DirectoryWalker.IsLink(entry))
            {
                throw new ToolInputException($"'{relative}' goes through a link; links are not followed");
            }
        }

        return full;
    }

    private (bool Exists, byte[]? Content)? Original(string path) =>
        applied is { Active: true } ? applied.Original(paths.Normalize(path)) : null;
}
