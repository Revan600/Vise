using Vise.Core.Agent;

namespace Vise.Core.Tests;

public class FinalReportTests
{
    [Theory]
    [InlineData("work\nSTATUS: done\nSUMMARY: x", ReportStatus.Done)]
    [InlineData("**STATUS:** blocked", ReportStatus.Blocked)]
    [InlineData("STATUS: blocked\n...\nSTATUS: done", ReportStatus.Done)]
    [InlineData("no status here", ReportStatus.Missing)]
    [InlineData("the STATUS: done line must start the line", ReportStatus.Missing)]
    public void Reads_the_last_status_line(string report, ReportStatus expected) =>
        Assert.Equal(expected, FinalReport.Status(report));
}
