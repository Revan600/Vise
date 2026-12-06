using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Workspace;

namespace Vise.Tools.Files;

public sealed class ReadTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    public const int MaxLines = 400;
    public const int MaxTargets = 10;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "read",
        $"Read text files with line numbers: one path, or up to {MaxTargets} targets (each a path and an optional line range) in one call; "
        + $"at most {MaxLines} lines per call in all.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string","description":"Path relative to the workspace root."},
              "start_line":{"type":"integer"},
              "end_line":{"type":"integer"},
              "targets":{"type":"array","items":{"type":"object","properties":{
                "path":{"type":"string"},"start_line":{"type":"integer"},"end_line":{"type":"integer"}},"required":["path"]}}}}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var targets = input["targets"] is JsonArray list
            ? [.. list.OfType<JsonObject>()]
            : ToolInput.String(input, "path") is { Length: > 0 } ? new List<JsonObject> { input } : [];
        if (targets.Count == 0)
        {
            throw new ToolInputException("path or targets is required");
        }

        if (targets.Count > MaxTargets)
        {
            return Task.FromResult(ToolOutcome.Error($"at most {MaxTargets} targets per call"));
        }

        var output = new StringBuilder();
        var budget = MaxLines;
        var failed = 0;
        foreach (var target in targets)
        {
            if (targets.Count > 1)
            {
                output.Append("=== ").Append(ToolInput.String(target, "path")).Append('\n');
            }

            if (!ReadOne(target, output, ref budget))
            {
                failed++;
            }
        }

        return Task.FromResult(failed == targets.Count ? ToolOutcome.Error(output.ToString()) : ToolOutcome.Ok(output.ToString()));
    }

    private bool ReadOne(JsonObject target, StringBuilder output, ref int budget)
    {
        var path = files.Normalize(ToolInput.RequiredString(target, "path"));
        if (!files.FileExists(path))
        {
            output.Append($"no file {path}\n");
            return false;
        }

        var content = files.Read(path);
        if (BinaryContent.Is(content))
        {
            output.Append($"{path} is binary\n");
            return false;
        }

        var decoded = text.DecodeText(content);
        var lines = TextFiles.Lines(decoded.Text);
        var start = Math.Max(1, ToolInput.Int(target, "start_line") ?? 1);
        var end = Math.Min(lines.Length, ToolInput.Int(target, "end_line") ?? lines.Length);
        if (start > lines.Length)
        {
            output.Append($"{path} has {lines.Length} lines\n");
            return false;
        }

        if (!decoded.IsUtf8)
        {
            output.Append($"[{path} is {decoded.EncodingName}; edits keep it so]\n");
        }

        var last = Math.Min(end, start + Math.Max(0, budget) - 1);
        for (var n = start; n <= last; n++)
        {
            output.Append(n).Append('\t').Append(lines[n - 1]).Append('\n');
        }

        budget -= Math.Max(0, last - start + 1);
        if (last < end)
        {
            output.Append($"[{path} has {lines.Length} lines; shown {start}-{last}; continue with start_line {last + 1}]\n");
        }

        return true;
    }
}
