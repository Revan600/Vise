using Vise.Abstractions.Testing;

namespace Vise.Testing.Tests;

public sealed class TestRunMemoryTests
{
    private static readonly Dictionary<string, byte[]?> Work = new() { ["a.cs"] = [1] };

    private static TestRun Run(string[] passed, params string[] failed) =>
        new(failed.Length > 0 ? TestRunState.Failed : TestRunState.Passed, new TestOutcomes(passed, [.. failed.Select(f => new TestFailure(f, "off"))]), null, "");

    [Fact]
    public void Each_test_counts_by_its_last_run_whatever_ran_with_it()
    {
        var memory = new TestRunMemory();

        memory.Record(Work, Run(["A.One", "A.Two"], "B.One"));
        memory.Record(Work, Run(["B.One"], "A.Two", "C.One"));

        Assert.Equal(["A.Two", "C.One"], memory.Failing);
        Assert.Equal(2, memory.Passing);
        Assert.Equal(2, memory.Runs);
    }

    [Fact]
    public void Before_any_run_nothing_fails_or_passes()
    {
        var memory = new TestRunMemory();

        Assert.Empty(memory.Failing);
        Assert.Equal(0, memory.Passing);
    }
}
