namespace Vise.Abstractions.Testing;

public sealed record TestFailure(string Name, string Message);

/// <summary>What a test run's result files or output say: the tests that passed and the ones that failed.</summary>
public sealed record TestOutcomes(IReadOnlyList<string> Passed, IReadOnlyList<TestFailure> Failed)
{
    public static readonly TestOutcomes None = new([], []);
}

/// <summary>Reads test results in one format; a project picks it by name in its configuration.</summary>
public interface ITestResultParser
{
    string Format { get; }

    /// <param name="resultsDirectory">The folder the test command wrote its result files to.</param>
    /// <param name="output">The test command's whole output.</param>
    TestOutcomes Parse(string resultsDirectory, string output);
}
