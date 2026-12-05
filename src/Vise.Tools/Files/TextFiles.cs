using System.Text;

namespace Vise.Tools.Files;

internal static class TextFiles
{
    public static string Decode(byte[] content) => new UTF8Encoding(false).GetString(content);

    public static byte[] Encode(string text) => new UTF8Encoding(false).GetBytes(text);

    /// <summary>Lines without their terminators.</summary>
    public static string[] Lines(string text)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = lines[i].TrimEnd('\r');
        }

        return text.EndsWith('\n') ? lines[..^1] : lines;
    }
}
