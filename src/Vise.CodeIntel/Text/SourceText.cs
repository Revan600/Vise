using System.Text;

namespace Vise.CodeIntel.Text;

/// <summary>
/// Source bytes as text: a byte order mark wins, then strict UTF-8, then the project's fallback encodings in order
/// (GB18030 for sources with Chinese comments), then Latin-1, which takes any bytes.
/// </summary>
public sealed class SourceText
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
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
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return (Encoding.UTF8.GetString(bytes[3..]), "utf-8");
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return (Encoding.Unicode.GetString(bytes[2..]), "utf-16le");
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return (Encoding.BigEndianUnicode.GetString(bytes[2..]), "utf-16be");
        }

        foreach (var encoding in (IEnumerable<Encoding>)[StrictUtf8, .. fallbacks])
        {
            try
            {
                return (encoding.GetString(bytes), encoding.WebName);
            }
            catch (DecoderFallbackException)
            {
            }
        }

        return (Encoding.Latin1.GetString(bytes), "iso-8859-1");
    }
}
