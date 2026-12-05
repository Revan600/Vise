namespace Vise.Workspace;

public static class BinaryContent
{
    private const int SniffBytes = 8192;

    /// <summary>A NUL byte in the first 8 KiB marks a file as binary, as git decides it.</summary>
    public static bool Is(ReadOnlySpan<byte> content) => content[..Math.Min(content.Length, SniffBytes)].Contains((byte)0);
}
