using Renci.SshNet;
using Renci.SshNet.Common;
using Vise.Env.Areas;

namespace Vise.Env.Ssh;

/// <summary>A build area on a remote machine, reached over SFTP.</summary>
public sealed class SftpAreaFiles(ISftpClient sftp, string root) : IAreaFiles
{
    public string Root => root;

    public bool Exists(string path) => sftp.Exists(Full(path));

    public byte[] Read(string path) => sftp.ReadAllBytes(Full(path));

    public void Write(string path, byte[] content) => SftpTree.Upload(sftp, Full(path), content);

    public void Delete(string path) => sftp.DeleteFile(Full(path));

    public bool IsReadOnly(string path) => !sftp.GetAttributes(Full(path)).OwnerCanWrite;

    public void SetReadOnly(string path, bool isReadOnly)
    {
        var full = Full(path);
        var attributes = sftp.GetAttributes(full);
        attributes.OwnerCanWrite = !isReadOnly;
        sftp.SetAttributes(full, attributes);
    }

    private string Full(string path) => SftpTree.Join(root, AreaPath.Checked(path));
}

/// <summary>Folder operations SFTP has no single request for.</summary>
public static class SftpTree
{
    public static string Join(string folder, string path) => $"{folder.TrimEnd('/')}/{path}";

    public static string Parent(string path)
    {
        var slash = path.TrimEnd('/').LastIndexOf('/');
        return slash <= 0 ? "/" : path[..slash];
    }

    public static void CreateDirectories(ISftpClient sftp, string directory)
    {
        if (directory == "/" || sftp.Exists(directory))
        {
            return;
        }

        CreateDirectories(sftp, Parent(directory));
        try
        {
            sftp.CreateDirectory(directory);
        }
        catch (SshException) when (sftp.Exists(directory))
        {
        }
    }

    /// <summary>Creates or replaces the file; SFTP's own write keeps the old tail of a longer file.</summary>
    public static void Upload(ISftpClient sftp, string path, byte[] content)
    {
        CreateDirectories(sftp, Parent(path));
        using var stream = new MemoryStream(content, writable: false);
        sftp.UploadFile(stream, path, canOverride: true);
    }

    public static void DeleteTree(ISftpClient sftp, string directory)
    {
        if (!sftp.Exists(directory))
        {
            return;
        }

        foreach (var entry in sftp.ListDirectory(directory))
        {
            // A name with a separator from the remote side would land outside the local folder.
            if (!AreaPath.IsPlainName(entry.Name))
            {
                continue;
            }

            // A link goes as a link: what it points at is not the area's to delete.
            if (entry.IsDirectory && !entry.IsSymbolicLink)
            {
                DeleteTree(sftp, entry.FullName);
            }
            else
            {
                sftp.DeleteFile(entry.FullName);
            }
        }

        sftp.DeleteDirectory(directory);
    }

    public static void Download(ISftpClient sftp, string directory, string localDirectory)
    {
        Directory.CreateDirectory(localDirectory);
        foreach (var entry in sftp.ListDirectory(directory))
        {
            // A name with a separator from the remote side would land outside the local folder.
            if (!AreaPath.IsPlainName(entry.Name))
            {
                continue;
            }

            var local = Path.Combine(localDirectory, entry.Name);
            if (entry.IsDirectory && !entry.IsSymbolicLink)
            {
                Download(sftp, entry.FullName, local);
                continue;
            }

            // Only plain files come back: a link could hand over a file from anywhere on the remote machine.
            if (!entry.IsRegularFile || entry.IsSymbolicLink)
            {
                continue;
            }

            using var file = File.Create(local);
            sftp.DownloadFile(entry.FullName, file);
        }
    }
}
