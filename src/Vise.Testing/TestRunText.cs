using System.Text;

namespace Vise.Testing;

/// <summary>A test run as the agent reads it: the verdict, each failure, and the end of the output when the run broke.</summary>
public static class TestRunText
{
    public const int MaxFailures = 30;
    public const int MaxMessageChars = 600;

    /// <summary>Takes the files the build wrote into the work and says so; empty when it wrote none.</summary>
    public static string Adopted(TestRun run, Abstractions.Work.IWorkChanges work)
    {
        if (run.Written.Count == 0)
        {
            return "";
        }

        work.Adopt(run.Written);
        return $"The build wrote these files, which are now part of your work: {string.Join(", ", run.Written.Keys.Order(StringComparer.Ordinal))}\n";
    }

    /// <summary>What the passing tests of the named classes or tests wrote, as Name: line, up to <paramref name="maxLines"/> lines.</summary>
    public static string Written(TestRun run, IReadOnlyList<string> names, int maxLines)
    {
        var text = new StringBuilder();
        var lines = 0;
        var failed = run.Outcomes.Failed.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (test, output) in run.Outcomes.Output.OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            if (failed.Contains(test) || !names.Any(n => Names(test, n)))
            {
                continue;
            }

            foreach (var line in output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (++lines > maxLines)
                {
                    return text.Append($"[output cut at {maxLines} lines]\n").ToString();
                }

                text.Append(test).Append(": ").Append(line).Append('\n');
            }
        }

        return text.Length == 0 ? "[the passing tests of the named classes wrote nothing the results keep]\n" : text.ToString();
    }

    // A test is named by its full name, by its class (Shop.CartTests.Total by CartTests or Shop.CartTests), or by itself.
    private static bool Names(string test, string name) =>
        test == name || test.StartsWith(name + ".", StringComparison.Ordinal) || test.Contains("." + name + ".", StringComparison.Ordinal)
        || test.EndsWith("." + name, StringComparison.Ordinal);

    public static string Format(TestRun run)
    {
        var text = new StringBuilder();
        text.Append("RESULT: ").Append(run.State switch
        {
            TestRunState.Passed => "pass",
            TestRunState.Failed => "fail",
            TestRunState.BuildFailed => "build failed",
            _ => "error",
        }).Append(" - ").Append(run.Reason).Append('\n');
        foreach (var failure in run.Outcomes.Failed.Take(MaxFailures))
        {
            var message = failure.Message.Length <= MaxMessageChars ? failure.Message : failure.Message[..MaxMessageChars] + "...";
            text.Append("[FAIL] ").Append(failure.Name).Append(message.Length > 0 ? ": " + message : "").Append('\n');
        }

        if (run.Outcomes.Failed.Count > MaxFailures)
        {
            text.Append($"[{run.Outcomes.Failed.Count - MaxFailures} more failures]\n");
        }

        foreach (var problem in run.Outcomes.Problems.Take(MaxFailures))
        {
            text.Append("[PROBLEM] ").Append(problem.Length <= MaxMessageChars ? problem : problem[..MaxMessageChars] + "...").Append('\n');
        }

        if (run.State is TestRunState.BuildFailed or TestRunState.Error && run.Command is { } command)
        {
            text.Append("--- end of output (").Append(command.LogPath).Append(")\n").Append(command.Tail);
        }

        return text.ToString();
    }
}
