using System.Text;

namespace Vise.Tools.Files;

public static class TextFiles
{
    /// <summary>Lenient UTF-8, for comparing lines; tools that show or change files decode through the project's encodings.</summary>
    public static string Decode(byte[] content) => new UTF8Encoding(false).GetString(content);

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
