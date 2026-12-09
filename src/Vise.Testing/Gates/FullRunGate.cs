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
        var merged = await work.MergeOntoLatestBaseAsync(cancellationToken);
        if (merged.Conflicts.Count > 0)
        {
            var note = merged.Rebased.Count > 0
                ? $"Cleanly rebased onto updated workspace: {string.Join(", ", merged.Rebased)}.\n"
                : "";
            return GateVerdict.Refuse(
                $"{note}The workspace changed these files since you started, and your changes conflict with its changes: {string.Join(", ", merged.Conflicts)}. "
                + "Their base has been moved to the workspace's current version; for text conflicts, git-style markers "
                + "(<<<<<<< your changes / ======= / >>>>>>> workspace) were written into the files. "
                + "Read them (or call read with from: \"workspace\" for the workspace's version), resolve every conflict, verify tests, and report done again.");
        }

        var rebasedNote = merged.Rebased.Count > 0
            ? $"Rebased onto updated workspace: {string.Join(", ", merged.Rebased)}.\n"
            : "";
        var run = await runner.RunAsync(merged.Changes, [], build: true, cancellationToken);
        var adopted = TestRunText.Adopted(run, work);
        testRuns?.Record(work.PendingChanges(), run);
        if (run.State == TestRunState.Passed)
        {
            var extra = string.Join("; ", new[] { merged.Rebased.Count > 0 ? $"rebased: {string.Join(", ", merged.Rebased)}" : "", adopted.Trim() }.Where(s => s.Length > 0));
            return GateVerdict.Pass(run.Reason + (extra.Length > 0 ? "; " + extra : ""));
        }

        if (run.State != TestRunState.Failed)
        {
            return GateVerdict.Refuse(rebasedNote + "The full run did not pass.\n" + TestRunText.Format(run));
        }

        var known = await baseFailures.GetAsync(cancellationToken);
        var newFailures = known is null ? run.Outcomes.Failed : [.. run.Outcomes.Failed.Where(f => !known.Contains(f.Name))];
        if (newFailures.Count == 0)
        {
            return GateVerdict.Pass($"{run.Outcomes.Failed.Count} test(s) fail on the base as well");
        }

        var text = new StringBuilder(rebasedNote);
        text.Append("The full run fails tests that pass on the base. Fix them, then report done again.\n");
        text.Append(TestRunText.Format(run with { Outcomes = run.Outcomes with { Failed = newFailures }, Reason = $"{newFailures.Count} new failure(s)" }));
        return GateVerdict.Refuse(text.ToString());
    }
}
