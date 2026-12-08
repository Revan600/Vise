using System.Text;

namespace Vise.Abstractions.IO;

/// <summary>
/// Writes a file whole or not at all: into a temporary file next to it, flushed to the disk, then moved over it. A crash
/// leaves the old content or the new one, never a part; a reader never sees a half-written file.
/// </summary>
public static class AtomicFile
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);
    private static readonly UTF8Encoding Utf8 = new(false);

    public static void WriteText(string path, string text) => Write(path, Utf8.GetBytes(text));

    /// <summary>Reads a file written with <see cref="WriteText"/>, sharing deletion so a concurrent replace does not collide on Windows.</summary>
    public static string ReadText(string path)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var reader = new StreamReader(stream, Utf8);
                return reader.ReadToEnd();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                          && e is not FileNotFoundException and not DirectoryNotFoundException
                                          && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Random.Shared.Next(5, 25));
            }
        }
    }

    public static void Write(string path, ReadOnlySpan<byte> content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            Replace(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    // On Windows a reader that opened the file without delete sharing blocks the move for a moment: it is retried.
    private static void Replace(string temporary, string path)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Random.Shared.Next(5, 25));
            }
        }
    }
}
