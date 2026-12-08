using System.Text.RegularExpressions;

namespace Vise.Core.Agent;

/// <summary>
/// A researcher's final document in the shape the research prompt asks for: it opens with a <c># </c> title line and has
/// <c>## </c> sections. Headings are matched by level, not by name: the document is written in the language of the question.
/// </summary>
public static partial class ResearchDocument
{
    public static ReportCheck Check { get; } = new(
        Is,
        "Your reply had no tool calls and is not the final document (it opens with a '# ' title line, then '## ' sections), "
        + "so it is not taken as your answer. Continue the work with your tools, or give the final document.");

    public static bool Is(string text) => Title().IsMatch(text) && Section().IsMatch(text);

    [GeneratedRegex(@"\A\s*#[ \t]+\S")]
    private static partial Regex Title();

    [GeneratedRegex(@"^##[ \t]+\S", RegexOptions.Multiline)]
    private static partial Regex Section();
}
