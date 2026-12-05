using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Tools.Sandbox;

namespace Vise.Tools.Files;

public sealed class FilesTool(WorkspaceSandbox sandbox) : ITool
{
    public const int MaxResults = 500;

    public ToolSchema Schema { get; } = new(
        "files",
        $"List file paths matching a glob (** any folders, * within a name), relative to the workspace root; at most {MaxResults}.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "glob":{"type":"string","description":"For example src/**/*.cs"}},
             "required":["glob"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var pattern = Glob.ToRegex(ToolInput.RequiredString(input, "glob"));
        var matches = sandbox.Files(sandbox.Root).Select(sandbox.Relative).Where(p => pattern.IsMatch(p)).Order(StringComparer.Ordinal).ToList();
        if (matches.Count == 0)
        {
            return Task.FromResult(ToolOutcome.Ok("no files match"));
        }

        var shown = string.Join('\n', matches.Take(MaxResults));
        var more = matches.Count > MaxResults ? $"\n[{matches.Count - MaxResults} more; narrow the glob]" : "";
        return Task.FromResult(ToolOutcome.Ok(shown + more));
    }
}
