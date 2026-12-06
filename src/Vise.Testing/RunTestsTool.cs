using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Testing;

/// <summary>Builds and runs tests on the agent's current work, in the project's environment.</summary>
public sealed class RunTestsTool(TestRunner runner, IWorkChanges work) : ITool
{
    public const string Name = "run_tests";

    public ToolSchema Schema { get; } = new(
        Name,
        "Build the project with your changes and run tests: the ones you name, or the project's default tests when you name none. "
        + "Name the tests that cover your change; the whole suite runs before your work is accepted.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "tests":{"type":"array","items":{"type":"string"},"description":"Test or class names, as the project's runner selects them."}}}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var names = (input["tests"] as JsonArray)?.Select(n => n?.ToString() ?? "").Where(n => n.Length > 0).ToList() ?? [];
        var run = await runner.RunAsync(work.PendingChanges(), names.Count > 0 ? names : runner.DefaultSelection, build: true, cancellationToken);
        var text = TestRunText.Format(run) + TestRunText.Adopted(run, work);
        return run.State == TestRunState.Passed ? ToolOutcome.Ok(text) : ToolOutcome.Error(text);
    }
}
