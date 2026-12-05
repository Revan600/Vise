using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Workspace;

namespace Vise.Tools.Files;

public sealed class ReadTool(IWorkspaceFiles files) : ITool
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

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {path}"));
        }

        var content = files.Read(path);
        if (BinaryContent.Is(content))
        {
            return Task.FromResult(ToolOutcome.Error($"{path} is binary"));
        }

        var lines = TextFiles.Lines(TextFiles.Decode(content));
        var start = Math.Max(1, ToolInput.Int(input, "start_line") ?? 1);
        var end = Math.Min(lines.Length, ToolInput.Int(input, "end_line") ?? lines.Length);
        if (start > lines.Length)
        {
            return Task.FromResult(ToolOutcome.Error($"{path} has {lines.Length} lines"));
        }

        var last = Math.Min(end, start + MaxLines - 1);
        var text = new StringBuilder();
        for (var n = start; n <= last; n++)
        {
            text.Append(n).Append('\t').Append(lines[n - 1]).Append('\n');
        }

        if (last < end)
        {
            text.Append($"[{path} has {lines.Length} lines; shown {start}-{last}; continue with start_line {last + 1}]\n");
        }

        return Task.FromResult(ToolOutcome.Ok(text.ToString()));
    }
}
