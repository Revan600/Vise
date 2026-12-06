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

        if (run.State is TestRunState.BuildFailed or TestRunState.Error && run.Command is { } command)
        {
            text.Append("--- end of output (").Append(command.LogPath).Append(")\n").Append(command.Tail);
        }

        return text.ToString();
    }
}
