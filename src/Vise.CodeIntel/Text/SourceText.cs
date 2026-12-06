using System.Text;

namespace Vise.CodeIntel.Text;

public enum LineEndings
{
    Lf,
    CrLf,

    /// <summary>Both kinds in one file: the text keeps them as they are.</summary>
    Mixed,
}

/// <summary>
/// Text decoded from a file, with what it takes to write it back the same way: encoding, byte order mark, line endings.
/// Unless the file mixes line endings, <see cref="Text"/> ends its lines with a bare line feed.
/// </summary>
public readonly record struct DecodedText(string Text, Encoding Encoding, bool Bom, LineEndings LineEndings = LineEndings.Lf)
{
    public string EncodingName => Encoding.WebName;

    public bool IsUtf8 => Encoding is UTF8Encoding;
}

public sealed class EncodingMismatchException(string message) : Exception(message);

/// <summary>
/// Source bytes as text: a byte order mark wins, then strict UTF-8, then the project's fallback encodings in order
/// (<c>code.fallbackEncodings</c>, such as <c>gb18030</c>), then Latin-1, which takes any bytes.
/// </summary>
public sealed class SourceText
{
    private const string CrLf = "\r\n";
    private const string Lf = "\n";
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding StrictUtf32 = new UTF32Encoding(false, false, throwOnInvalidCharacters: false);
    private static readonly Encoding StrictUtf32BigEndian = new UTF32Encoding(true, false, throwOnInvalidCharacters: false);
    private static readonly Encoding StrictLatin1 = Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private readonly IReadOnlyList<Encoding> fallbacks;

    static SourceText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <param name="fallbacks">Encoding names such as <c>gb18030</c> or <c>windows-1251</c>, tried in order.</param>
    public SourceText(IEnumerable<string> fallbacks)
    {
        this.fallbacks = [.. fallbacks.Select(name => Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback))];
    }

    public static SourceText Utf8Only { get; } = new([]);

    public (string Text, string Encoding) Decode(ReadOnlySpan<byte> bytes)
    {
        var decoded = DecodeText(bytes);
        return (decoded.Text, decoded.EncodingName);
    }

    public DecodedText DecodeText(ReadOnlySpan<byte> bytes)
    {
        // A UTF-8 mark before bytes that are not UTF-8 is no UTF-8 file: the fallbacks below read it whole.
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) && Valid(bytes[3..]))
        {
            return Normalize(StrictUtf8.GetString(bytes[3..]), StrictUtf8, true);
        }

        // UTF-32 first: its little-endian mark starts with UTF-16's.
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]) && bytes.Length % 4 == 0)
        {
            return Normalize(StrictUtf32.GetString(bytes[4..]), StrictUtf32, true);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF]) && bytes.Length % 4 == 0)
        {
            return Normalize(StrictUtf32BigEndian.GetString(bytes[4..]), StrictUtf32BigEndian, true);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Normalize(Encoding.Unicode.GetString(bytes[2..]), Encoding.Unicode, true);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Normalize(Encoding.BigEndianUnicode.GetString(bytes[2..]), Encoding.BigEndianUnicode, true);
        }

        foreach (var encoding in (IEnumerable<Encoding>)[StrictUtf8, .. fallbacks])
        {
            try
            {
                return Normalize(encoding.GetString(bytes), encoding, false);
            }
            catch (DecoderFallbackException)
            {
            }
        }

        return Normalize(Encoding.Latin1.GetString(bytes), StrictLatin1, false);
    }

    /// <summary>
    /// The text with the line endings, in the encoding and with the byte order mark the file had; refuses characters that
    /// encoding cannot hold.
    /// </summary>
    public static byte[] Encode(string text, DecodedText original)
    {
        text = original.LineEndings switch
        {
            LineEndings.CrLf => text.Replace(CrLf, Lf, StringComparison.Ordinal).Replace(Lf, CrLf, StringComparison.Ordinal),
            LineEndings.Lf => text.Replace(CrLf, Lf, StringComparison.Ordinal),
            _ => text,
        };
        byte[] body;
        try
        {
            body = original.Encoding.GetBytes(text);
        }
        catch (EncoderFallbackException e)
        {
            var character = e.CharUnknownHigh != default ? $"{e.CharUnknownHigh}{e.CharUnknownLow}" : e.CharUnknown.ToString();
            throw new EncodingMismatchException($"the file is {original.EncodingName}, which cannot hold '{character}'");
        }

        if (!original.Bom)
        {
            return body;
        }

        // The decoders run without byte order marks, so the mark comes from the encoding's kind.
        byte[] mark = original.Encoding switch
        {
            UTF8Encoding => [0xEF, 0xBB, 0xBF],
            UnicodeEncoding { CodePage: 1201 } => [0xFE, 0xFF],
            UnicodeEncoding => [0xFF, 0xFE],
            UTF32Encoding { CodePage: 12001 } => [0x00, 0x00, 0xFE, 0xFF],
            UTF32Encoding => [0xFF, 0xFE, 0x00, 0x00],
            _ => [],
        };
        return [.. mark, .. body];
    }

    public static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);

    private static bool Valid(ReadOnlySpan<byte> bytes)
    {
        try
        {
            StrictUtf8.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static DecodedText Normalize(string raw, Encoding encoding, bool bom)
    {
        var crlf = 0;
        var lf = 0;
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\n')
            {
                lf++;
                crlf += i > 0 && raw[i - 1] == '\r' ? 1 : 0;
            }
        }

        return crlf == 0 ? new DecodedText(raw, encoding, bom, LineEndings.Lf)
            : crlf == lf ? new DecodedText(raw.Replace(CrLf, Lf, StringComparison.Ordinal), encoding, bom, LineEndings.CrLf)
            : new DecodedText(raw, encoding, bom, LineEndings.Mixed);
    }
}
