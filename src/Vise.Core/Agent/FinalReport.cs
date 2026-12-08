using System.Text.RegularExpressions;

namespace Vise.Core.Agent;

public enum ReportStatus
{
    Missing,
    Done,
    Blocked,
}

/// <summary>Reads the <c>STATUS:</c> line an implementer ends its report with; the last one counts.</summary>
public static partial class FinalReport
{
    /// <summary>An implementer's answer: a report with a STATUS line.</summary>
    public static ReportCheck Check { get; } = new(
        report => Status(report) != ReportStatus.Missing,
        "Your reply had no tool calls and no report (no STATUS line), so it is not taken as your answer. Continue the work "
        + "with your tools, or give the final report.");

    public static ReportStatus Status(string report)
    {
        var matches = StatusLine().Matches(report);
        return matches.Count == 0
            ? ReportStatus.Missing
            : matches[^1].Groups[1].Value.Equals("done", StringComparison.OrdinalIgnoreCase) ? ReportStatus.Done : ReportStatus.Blocked;
    }

    [GeneratedRegex(@"^\W*STATUS:\W*(done|blocked)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex StatusLine();
}
