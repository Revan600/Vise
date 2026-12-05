using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Tools.Sandbox;

namespace Vise.Tools.Files;

public sealed class ReadTool(WorkspaceSandbox sandbox) : ITool
{
    public const int MaxLines = 400;

    public ToolSchema Schema { get; } = new(
        "read",
        $"Read a text file, with line numbers. Give start_line and end_line for a part; at most {MaxLines} lines per call.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string","description":"Path relative to the workspace root."},
              "start_line":{"type":"integer"},
              "end_line":{"type":"integer"}},
             "required":["path"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = sandbox.Resolve(ToolInput.RequiredString(input, "path"));
        if (!File.Exists(path))
        {
            return ToolOutcome.Error($"no file {sandbox.Relative(path)}");
        }

        if (TextFiles.IsBinary(path))
        {
            return ToolOutcome.Error($"{sandbox.Relative(path)} is binary");
        }

        var lines = await File.ReadAllLinesAsync(path, cancellationToken);
        var start = Math.Max(1, ToolInput.Int(input, "start_line") ?? 1);
        var end = Math.Min(lines.Length, ToolInput.Int(input, "end_line") ?? lines.Length);
        if (start > lines.Length)
        {
            return ToolOutcome.Error($"{sandbox.Relative(path)} has {lines.Length} lines");
        }

        var last = Math.Min(end, start + MaxLines - 1);
        var text = new StringBuilder();
        for (var n = start; n <= last; n++)
        {
            text.Append(n).Append('\t').Append(lines[n - 1]).Append('\n');
        }

        if (last < end)
        {
            text.Append($"[{sandbox.Relative(path)} has {lines.Length} lines; shown {start}-{last}; continue with start_line {last + 1}]\n");
        }

        return ToolOutcome.Ok(text.ToString());
    }
}
