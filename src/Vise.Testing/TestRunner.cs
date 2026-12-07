using System.Text.RegularExpressions;
using System.Xml;
using Vise.Abstractions.Env;
using Vise.Abstractions.Testing;
using Vise.Config.Project;
using Vise.Testing.Parsers;

namespace Vise.Testing;

public enum TestRunState
{
    Passed,
    Failed,
    BuildFailed,

    /// <summary>The run itself went wrong: timed out, stalled, crashed, or the tests are not configured.</summary>
    Error,
}

/// <param name="Command">The command the verdict rests on: the failing build, or the test command.</param>
/// <param name="Written">Source files the build or tests wrote: path to content, or null when deleted.</param>
public sealed record TestRun(TestRunState State, TestOutcomes Outcomes, CommandResult? Command, string Reason)
{
    public IReadOnlyDictionary<string, byte[]?> Written { get; init; } = new Dictionary<string, byte[]?>();
}

/// <summary>Builds and tests the work in an environment, with the project's commands and result format.</summary>
public sealed class TestRunner(ProjectConfig config, IEnvironment environment, string resultsRoot)
{
    /// <summary>What an agent's run with no names runs; empty for the whole suite.</summary>
    public IReadOnlyList<string> DefaultSelection => config.Tests?.DefaultSelection ?? [];

    /// <summary>The project's runner selects whole classes only (<c>tests.selection.names</c>).</summary>
    public bool WholeClasses => config.Tests?.Selection?.Names == SelectionConfig.ClassNames;

    /// <param name="selection">Tests or classes to run; empty for the whole suite.</param>
    /// <param name="build">Run the project's build command first.</param>
    public async Task<TestRun> RunAsync(IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<string> selection, bool build, CancellationToken cancellationToken)
    {
        if (config.Tests is not { } tests)
        {
            return new TestRun(TestRunState.Error, TestOutcomes.None, null, "the project configures no test command (.vise/vise.json, tests)");
        }

        var pattern = new Regex(tests.Selection?.NamePattern ?? SelectionConfig.SafeName, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (selection.Where(n => !pattern.IsMatch(n)).ToList() is { Count: > 0 } refused)
        {
            return new TestRun(TestRunState.Error, TestOutcomes.None, null,
                $"test names go into a command line and may hold only letters, digits and _ . : / - [ ] = , * + @ # ~ (no spaces, quotes or shell "
                + $"characters); refused: {string.Join(", ", refused.Take(5).Select(n => $"'{n}'"))}");
        }

        var results = Path.Combine(resultsRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(results);
        var commands = new List<CommandSpec>();
        if (build && config.Build is { } buildCommand)
        {
            commands.Add(Spec(buildCommand.Command, buildCommand.TimeoutMinutes, buildCommand.SilenceMinutes));
        }

        var testCommand = tests.Command.Replace("{selection}", Selection(tests, selection), StringComparison.Ordinal);
        commands.Add(Spec(testCommand, tests.TimeoutMinutes, tests.SilenceMinutes));

        var run = await environment.RunAsync(changes, commands, results, cancellationToken);
        // Files a broken or stopped run wrote are no work of a build: only a run that built and tested is taken from.
        var verdict = await VerdictAsync(tests, build, run.Commands, results, cancellationToken);
        return verdict.State is TestRunState.Passed or TestRunState.Failed ? verdict with { Written = run.Written } : verdict;
    }

    private async Task<TestRun> VerdictAsync(TestConfig tests, bool build, IReadOnlyList<CommandResult> ran, string results, CancellationToken cancellationToken)
    {
        var last = ran[^1];
        if (build && config.Build is not null && ran.Count == 1 && !last.Succeeded)
        {
            return new TestRun(TestRunState.BuildFailed, TestOutcomes.None, last, Ended(last, "the build failed"));
        }

        if (last.End != CommandEnd.Exited)
        {
            return new TestRun(TestRunState.Error, TestOutcomes.None, last, Ended(last, "the test command failed"));
        }

        var parser = ParserRegistry.Create(tests.Results);
        TestOutcomes outcomes;
        try
        {
            outcomes = parser?.Parse(results, await File.ReadAllTextAsync(last.LogPath, cancellationToken)) ?? TestOutcomes.None;
        }
        catch (Exception e) when (e is XmlException or RegexMatchTimeoutException or IOException or UnauthorizedAccessException)
        {
            return new TestRun(TestRunState.Error, TestOutcomes.None, last, $"the test results could not be read ({tests.Results.Format}): {e.Message}");
        }

        // A problem outside any test (a crashed test host) first: failures the base has too must not let it pass as known.
        if (outcomes.Problems.Count > 0)
        {
            return new TestRun(TestRunState.Error, outcomes, last, $"the results report {outcomes.Problems.Count} problem(s) outside any test: {string.Join("; ", outcomes.Problems.Take(3))}");
        }

        if (outcomes.Failed.Count > 0)
        {
            return new TestRun(TestRunState.Failed, outcomes, last, $"{outcomes.Failed.Count} test(s) failed");
        }

        if (last.ExitCode != 0)
        {
            return new TestRun(TestRunState.Error, outcomes, last,
                $"the test command exited with {last.ExitCode} and its results name no failing test{LastWord(last)}");
        }

        // Results read from files or lines that name no test at all are no proof of a pass: the path, the format or the selection is wrong.
        return parser is not null && outcomes.PassedCount == 0
            ? new TestRun(TestRunState.Error, outcomes, last, $"the test command passed, but its results ({tests.Results.Format}) name no test that ran: check the results path, the format or the selection")
            : new TestRun(TestRunState.Passed, outcomes, last, $"{outcomes.PassedCount} test(s) passed");
    }

    private static CommandSpec Spec(string command, double timeoutMinutes, double silenceMinutes) =>
        new(command, TimeSpan.FromMinutes(timeoutMinutes), TimeSpan.FromMinutes(silenceMinutes));

    private static string Selection(TestConfig tests, IReadOnlyList<string> names)
    {
        if (names.Count == 0 || tests.Selection is not { } selection)
        {
            return "";
        }

        var items = string.Join(selection.Separator, names.Select(n => selection.Item.Replace("{name}", n, StringComparison.Ordinal)));
        return selection.Format.Replace("{items}", items, StringComparison.Ordinal);
    }

    // A command that fails before any test usually says why in its last line ("no test class X"): it leads the answer, so
    // the agent need not read the output to learn it.
    private static string LastWord(CommandResult command)
    {
        var line = command.Tail.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        return line is null ? "" : $"; its last line: {(line.Length <= TestRunText.MaxMessageChars ? line : line[..TestRunText.MaxMessageChars] + "...")}";
    }

    private static string Ended(CommandResult command, string what) => command.End switch
    {
        CommandEnd.TimedOut => $"{what}: it ran past its time limit",
        CommandEnd.Stalled => $"{what}: it printed nothing for too long",
        _ => $"{what} with exit code {command.ExitCode}",
    };
}
