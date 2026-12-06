namespace Vise.Workspace;

public static class BinaryContent
{
    private const int SniffBytes = 8192;

    /// <summary>
    /// A NUL byte in the first 8 KiB marks a file as binary, as git decides it; UTF-16 text, whose every other byte is often
    /// NUL, is known by its byte order mark (UTF-32's mark, which starts alike, is not text here).
    /// </summary>
    public static bool Is(ReadOnlySpan<byte> content)
    {
        var utf16 = (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) && !content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]))
            || content.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]);
        return !(utf16 && content.Length % 2 == 0) && content[..Math.Min(content.Length, SniffBytes)].Contains((byte)0);
    }
}
