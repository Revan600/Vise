using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Testing;

/// <summary>Builds and runs tests on the agent's current work, in the project's environment.</summary>
/// <param name="refusal">
/// Where the runner takes whole classes only: why a name is not a test class, with what to name instead, or null for one
/// that is. Such a name is answered before anything builds.
/// </param>
public sealed class RunTestsTool(TestRunner runner, IWorkChanges work, TestRunMemory? memory = null, Func<string, string?>? refusal = null) : ITool
{
    public const string Name = "run_tests";

    public ToolSchema Schema { get; } = new(
        Name,
        "Build the project with your changes and run tests: the ones you name, or the project's default tests when you name none. "
        + "Name the tests that cover your change; the whole suite runs before your work is accepted. A run takes a while: make all the "
        + "fixes you can, then run once for them. To read a value the code computes, have a test write it and run with output true: "
        + $"what the passing tests you named wrote comes back (up to {MaxOutputLines} lines, where the results keep it).",
        new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["tests"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = runner.WholeClasses
                        ? "Test class names: the project's runner runs whole classes, so to run one test name its class."
                        : "Test or class names, as the project's runner selects them.",
                },
                ["output"] = new JsonObject { ["type"] = "boolean", ["description"] = "Also return what the passing tests you named wrote." },
            },
        });

    public const int MaxOutputLines = 80;

    public ToolAccess Access => ToolAccess.Write;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var names = (input["tests"] as JsonArray)?.Select(n => n?.ToString() ?? "").Where(n => n.Length > 0).ToList() ?? [];
        if (runner.WholeClasses && refusal is not null && names.Select(refusal).OfType<string>().ToList() is { Count: > 0 } refused)
        {
            return ToolOutcome.Error($"RESULT: not run - the project's runner runs whole test classes: {string.Join("; ", refused)}\n");
        }

        var merged = await work.MergeOntoLatestBaseAsync(cancellationToken);
        if (merged.Conflicts.Count > 0)
        {
            var note = merged.Rebased.Count > 0
                ? $"Cleanly rebased onto updated workspace: {string.Join(", ", merged.Rebased)}.\n"
                : "";
            return ToolOutcome.Error(
                $"RESULT: not run - merge conflict(s) with updated workspace.\n{note}"
                + $"The workspace changed these files since you edited them, and your changes conflict: {string.Join(", ", merged.Conflicts)}. "
                + "Their base has been moved to the workspace's current version; for text conflicts, git-style markers "
                + "(<<<<<<< your changes / ======= / >>>>>>> workspace) were written into the files. "
                + "Read them (or call read with from: \"workspace\" for the workspace's version), resolve every conflict, and run tests again.\n");
        }

        var run = await runner.RunAsync(merged.Changes, names.Count > 0 ? names : runner.DefaultSelection, build: true, cancellationToken);
        var prefix = merged.Rebased.Count > 0
            ? $"[rebased onto updated workspace: {string.Join(", ", merged.Rebased)} — re-read them before editing further]\n"
            : "";
        var text = prefix + TestRunText.Format(run) + TestRunText.Adopted(run, work);
        // Kept against the work as it is now, with what the build wrote; a run refused before it started is no evidence.
        if (run.Command is not null)
        {
            memory?.Record(work.PendingChanges(), run);
        }

        if (input["output"]?.ToString() is "true" or "True" && names.Count > 0)
        {
            text += "--- what the passing tests wrote\n" + TestRunText.Written(run, names, MaxOutputLines);
        }

        if (memory is { Runs: > TestRunMemory.ManyRuns } m)
        {
            text += $"[test run {m.Runs} of this work: each takes a while; make all the fixes you can, then run once for them]\n";
        }

        return run.State == TestRunState.Passed ? ToolOutcome.Ok(text) : ToolOutcome.Error(text);
    }
}
