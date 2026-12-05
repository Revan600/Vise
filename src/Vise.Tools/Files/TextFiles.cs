namespace Vise.Tools.Files;

internal static class TextFiles
{
    private const int SniffBytes = 8192;

    public static bool IsBinary(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> buffer = stackalloc byte[SniffBytes];
        var read = stream.Read(buffer);
        return buffer[..read].Contains((byte)0);
    }
}
