namespace Vise.Snapshots.Diff;

/// <summary>A text as lines without their terminators; carriage returns stay part of the line.</summary>
public sealed record TextLines(IReadOnlyList<string> Lines, bool EndsWithNewline)
{
    public static readonly TextLines Empty = new([], true);

    public static TextLines Parse(string text)
    {
        if (text.Length == 0)
        {
            return Empty;
        }

        var lines = text.Split('\n');
        var endsWithNewline = text[^1] == '\n';
        return new TextLines(endsWithNewline ? lines[..^1] : lines, endsWithNewline);
    }

    public string Join() =>
        Lines.Count == 0 ? "" : string.Join('\n', Lines) + (EndsWithNewline ? "\n" : "");
}
