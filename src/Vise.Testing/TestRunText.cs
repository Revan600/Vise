using System.Text;
using System.Text.RegularExpressions;

namespace Vise.Testing;

/// <summary>A test run as the agent reads it: the verdict, each failure, and the end of the output when the run broke.</summary>
public static class TestRunText
{
    public const int MaxFailures = 30;
    public const int MaxMessageChars = 600;

    // The failures' messages share half an answer: one failing test may show a whole table of values, and thirty still fit
    // with at least MaxMessageChars each.
    private const int MessageBudget = Abstractions.Tools.ToolOutcome.MaxChars / 2;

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
        // Only tests that passed: a failed or skipped one has its own say.
        var passed = run.Outcomes.Passed.ToHashSet(StringComparer.Ordinal);
        var patterns = names.Select(Pattern).ToList();
        foreach (var (test, output) in run.Outcomes.Output.OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            if (!passed.Contains(test) || !patterns.Any(p => p.IsMatch(test)))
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

        // Some projects' results keep no output at all; a failing test's message always comes back, so that is the way left.
        return text.Length == 0
            ? "[the passing tests of the named classes wrote nothing the results keep; to read a value, make a test fail with it in "
              + "the assertion message, which comes back with the failure]\n"
            : text.ToString();
    }

    // A name stands for whole parts of a test's name, with * and ? as wildcards: Shop.CartTests.Total(n: 1) by CartTests,
    // Shop.CartTests or Total; tests/test_cart.py::TestCart::test_total[1] by TestCart or the file; CartSpec#total by total.
    private static Regex Pattern(string name)
    {
        var body = new StringBuilder();
        foreach (var c in name)
        {
            body.Append(c switch
            {
                '*' => ".*",
                '?' => ".",
                _ => Regex.Escape(c.ToString()),
            });
        }

        return new Regex($@"(?:^|[.:#/ ]){body}(?:$|[.:#/ (\[])", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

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
        var shown = run.Outcomes.Failed.Take(MaxFailures).ToList();
        var room = Math.Max(MaxMessageChars, MessageBudget / Math.Max(1, shown.Count));
        foreach (var failure in shown)
        {
            var message = failure.Message.Length <= room ? failure.Message : failure.Message[..room] + "...";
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
