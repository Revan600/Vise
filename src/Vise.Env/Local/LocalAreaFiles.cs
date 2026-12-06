using Vise.Env.Areas;

namespace Vise.Env.Local;

public sealed class LocalAreaFiles(string root) : IAreaFiles
{
    public string Root { get; } = Path.GetFullPath(root);

    public bool Exists(string path) => File.Exists(Full(path));

    public byte[] Read(string path) => File.ReadAllBytes(Full(path));

    public void Write(string path, byte[] content)
    {
        var full = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
    }

    public void Delete(string path) => File.Delete(Full(path));

    public bool IsReadOnly(string path) => File.GetAttributes(Full(path)).HasFlag(FileAttributes.ReadOnly);

    public void SetReadOnly(string path, bool isReadOnly)
    {
        var full = Full(path);
        var attributes = File.GetAttributes(full);
        File.SetAttributes(full, isReadOnly ? attributes | FileAttributes.ReadOnly : attributes & ~FileAttributes.ReadOnly);
    }

    private string Full(string path) => Path.Combine(Root, AreaPath.Checked(path).Replace('/', Path.DirectorySeparatorChar));
}

/// <summary>A lock file held open without sharing; the system releases it when the process dies.</summary>
public sealed class FileLock(string path) : IAreaLock
{
    public IDisposable? TryAcquire()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
