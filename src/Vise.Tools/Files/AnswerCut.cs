namespace Vise.Tools.Files;

internal static class AnswerCut
{
    /// <summary>The text within <paramref name="room"/> characters, cut at a line end when there is one in reach, with a note.</summary>
    public static string Within(string text, int room, string note)
    {
        if (text.Length <= room)
        {
            return text;
        }

        var end = text.LastIndexOf('\n', Math.Max(0, room - 1));
        return text[..(end > 0 ? end : Math.Max(0, room))] + $"\n[{note}]\n";
    }
}
