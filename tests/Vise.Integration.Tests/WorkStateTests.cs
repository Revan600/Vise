using Vise.Abstractions.Testing;
using Vise.Cli.Running;
using Vise.Testing;
using Vise.TestSupport;

namespace Vise.Integration.Tests;

public sealed class WorkStateTests
{
    private const string Diff = "diff --git a/src/a.cs b/src/a.cs\n--- a/src/a.cs\n+++ b/src/a.cs\n@@ -1,2 +1,2 @@\n-old\n+new\n+more\n context\n";

    [Fact]
    public void The_state_names_the_files_against_the_base_and_the_tests_failing_now()
    {
        var work = new FakeWorkChanges { DiffText = Diff };
        var tests = new TestRunMemory();
        tests.Record(work.PendingChanges(), new TestRun(TestRunState.Failed, new TestOutcomes(["A.One"], [new TestFailure("A.Two", "off")]), null, ""));

        var state = ImplementRun.WorkState(work, tests);

        Assert.Equal("the work against its base now (from the files): Changed files (1):\n  src/a.cs +2 -1\n"
            + "tests failing at their last run (1): A.Two; passing at their last run: 1\n", state);
    }

    [Fact]
    public void Without_changes_or_test_runs_the_state_says_so_and_no_more()
    {
        Assert.Equal("the work against its base now (from the files): no changes\n", ImplementRun.WorkState(new FakeWorkChanges(), new TestRunMemory()));
    }

    [Fact]
    public void A_long_list_of_files_is_cut_at_a_line()
    {
        var many = string.Concat(Enumerable.Range(0, 400).Select(i => $"diff --git a/src/file{i:D4}.cs b/src/file{i:D4}.cs\n@@ -1 +1 @@\n-a\n+b\n"));

        var state = ImplementRun.WorkState(new FakeWorkChanges { DiffText = many }, new TestRunMemory());

        Assert.EndsWith("  [the list is cut; changes shows it whole]\n", state, StringComparison.Ordinal);
        Assert.True(state.Length < 4_200);
        Assert.DoesNotContain(state.Split('\n'), l => l.StartsWith("  src/file", StringComparison.Ordinal) && !l.EndsWith(" +1 -1", StringComparison.Ordinal));
    }
}
