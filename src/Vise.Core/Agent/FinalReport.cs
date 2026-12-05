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
