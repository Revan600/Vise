using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.Tools.Files;

namespace Vise.Tools.Code;

public sealed class SymbolsTool(IWorkspaceFiles files, CodeIndex index) : ITool
{
    public const int MaxLines = 400;

    public ToolSchema Schema { get; } = new(
        "symbols",
        $"Outline of a source file: every definition with its kind, qualified name and lines; at most {MaxLines}.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{"path":{"type":"string","description":"File relative to the workspace root."}},"required":["path"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {path}"));
        }

        if (index.File(path) is not { } file)
        {
            return Task.FromResult(ToolOutcome.Error($"{path}: no language definition covers this file; read it instead"));
        }

        if (file.Definitions.Count == 0)
        {
            return Task.FromResult(ToolOutcome.Ok($"{path}: no definitions found"));
        }

        var text = new StringBuilder();
        foreach (var d in file.Definitions.Take(MaxLines))
        {
            text.Append(d.Line).Append('-').Append(d.EndLine).Append(' ').Append(d.Kind).Append(' ').Append(d.Qualified).Append('\n');
        }

        if (file.Definitions.Count > MaxLines)
        {
            text.Append($"[{file.Definitions.Count - MaxLines} more; read the file by line ranges]\n");
        }

        return Task.FromResult(ToolOutcome.Ok(text.ToString()));
    }
}
