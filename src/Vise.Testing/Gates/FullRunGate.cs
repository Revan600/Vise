using System.Text;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Testing;
using Vise.Abstractions.Work;

namespace Vise.Testing.Gates;

/// <summary>
/// "Done" holds only when the work, merged onto the workspace as it is now, builds and passes the whole suite. Failures
/// the base already had are not the agent's.
/// </summary>
/// <param name="testRuns">Where the agent's own runs are kept: a full run on the work is the newest of them.</param>
public sealed class FullRunGate(TestRunner runner, IWorkChanges work, BaseFailures baseFailures, TestRunMemory? testRuns = null) : IDoneGate
{
    public string Name => "full-run";

    public async Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
    {
        var merged = work.MergeOntoLatestBase();
        if (merged.Conflicts.Count > 0)
        {
            return GateVerdict.Refuse(
                $"The workspace changed these files since you started, and your changes conflict with its changes: {string.Join(", ", merged.Conflicts)}. "
                + "Read them again, carry your change over onto their current content, and report done again.");
        }

        var run = await runner.RunAsync(merged.Changes, [], build: true, cancellationToken);
        var adopted = TestRunText.Adopted(run, work);
        testRuns?.Record(work.PendingChanges(), run);
        if (run.State == TestRunState.Passed)
        {
            return GateVerdict.Pass(run.Reason + (adopted.Length > 0 ? "; " + adopted.Trim() : ""));
        }

        if (run.State != TestRunState.Failed)
        {
            return GateVerdict.Refuse("The full run did not pass.\n" + TestRunText.Format(run));
        }

        var known = await baseFailures.GetAsync(cancellationToken);
        var newFailures = known is null ? run.Outcomes.Failed : [.. run.Outcomes.Failed.Where(f => !known.Contains(f.Name))];
        if (newFailures.Count == 0)
        {
            return GateVerdict.Pass($"{run.Outcomes.Failed.Count} test(s) fail on the base as well");
        }

        var text = new StringBuilder("The full run fails tests that pass on the base. Fix them, then report done again.\n");
        text.Append(TestRunText.Format(run with { Outcomes = run.Outcomes with { Failed = newFailures }, Reason = $"{newFailures.Count} new failure(s)" }));
        return GateVerdict.Refuse(text.ToString());
    }
}
