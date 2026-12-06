namespace Vise.Abstractions.Testing;

public sealed record TestFailure(string Name, string Message);

/// <summary>What a test run's result files or output say: the tests that passed and the ones that failed.</summary>
/// <param name="UnnamedPassed">Tests a result file counts as passed without naming them (a JUnit suite's totals).</param>
public sealed record TestOutcomes(IReadOnlyList<string> Passed, IReadOnlyList<TestFailure> Failed, int UnnamedPassed = 0)
{
    public static readonly TestOutcomes None = new([], []);

    public int PassedCount => Passed.Count + UnnamedPassed;

    /// <summary>What the results report outside any one test: a test host that crashed, a class that could not be set up.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>What tests wrote while they ran, by test name, where the results keep it.</summary>
    public IReadOnlyDictionary<string, string> Output { get; init; } = new Dictionary<string, string>();
}

/// <summary>Reads test results in one format; a project picks it by name in its configuration.</summary>
public interface ITestResultParser
{
    string Format { get; }

    /// <param name="resultsDirectory">The folder the test command wrote its result files to.</param>
    /// <param name="output">The test command's whole output.</param>
    TestOutcomes Parse(string resultsDirectory, string output);
}
