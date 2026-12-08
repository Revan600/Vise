using System.IO.Compression;

namespace Vise.Workspace;

/// <summary>File contents by SHA-256, compressed. Shared by every session of a project; writes are atomic.</summary>
public sealed class ObjectStore(string directory)
{
    public string Put(byte[] content)
    {
        var hash = ContentHash.Of(content);
        var path = PathOf(hash);
        if (File.Exists(path))
        {
            return hash;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = File.Create(temp))
        using (var deflate = new DeflateStream(file, CompressionLevel.Fastest))
        {
            deflate.Write(content);
        }

        try
        {
            File.Move(temp, path, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(path))
        {
            // Another run wrote the exact same content hash simultaneously.
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        return hash;
    }

    public byte[] Get(string hash)
    {
        using var file = File.OpenRead(PathOf(hash));
        using var deflate = new DeflateStream(file, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        deflate.CopyTo(buffer);
        return buffer.ToArray();
    }

    private string PathOf(string hash) => Path.Combine(directory, hash[..2], hash[2..]);
}
