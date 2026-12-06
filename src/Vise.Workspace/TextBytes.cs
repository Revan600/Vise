using System.Text;

namespace Vise.Workspace;

/// <summary>
/// File bytes as text for diffs and merges, and back to the same bytes: UTF-16 by its byte order mark, UTF-8 when valid,
/// anything else byte for byte (Latin-1 maps every byte to one character), so no encoding is ever damaged.
/// </summary>
public static class TextBytes
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding Utf8 = new(false);

    // One array per mark: codecs compare equal by them.
    private static readonly byte[] LittleEndian = [0xFF, 0xFE];
    private static readonly byte[] BigEndian = [0xFE, 0xFF];
    private static readonly byte[] NoMark = [];

    /// <summary>How the bytes were read: the encoding and its byte order mark (empty for none).</summary>
    public readonly record struct Codec(Encoding Encoding, byte[] Mark);

    public static Codec Of(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return new Codec(Encoding.Unicode, LittleEndian);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return new Codec(Encoding.BigEndianUnicode, BigEndian);
        }

        try
        {
            StrictUtf8.GetCharCount(bytes);
            return new Codec(Utf8, NoMark);
        }
        catch (DecoderFallbackException)
        {
            return new Codec(Encoding.Latin1, NoMark);
        }
    }

    public static string Decode(ReadOnlySpan<byte> bytes, Codec codec) => codec.Encoding.GetString(bytes[codec.Mark.Length..]);

    public static string Decode(ReadOnlySpan<byte> bytes) => Decode(bytes, Of(bytes));

    public static byte[] Encode(string text, Codec codec) => [.. codec.Mark, .. codec.Encoding.GetBytes(text)];
}
