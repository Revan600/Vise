using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.Tools.Files;

namespace Vise.Tools.Code;

public sealed class SymbolsTool(IWorkspaceFiles files, CodeIndex index, ReadOptions? options = null) : ITool
{
    public const int MaxLines = 400;
    private readonly int lineChars = (options ?? new ReadOptions()).OutlineLineChars;

    public ToolSchema Schema { get; } = new(
        "symbols",
        $"Outline of a source file: every definition with its lines, kind and signature, indented under what holds it, and the first "
        + $"sentence of its doc comment after //; at most {MaxLines}. start_line/end_line "
        + "limit it to the definitions that reach into that range (for a big file whose outline is cut).",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string","description":"File relative to the workspace root."},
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

        if (index.File(path) is not { } file)
        {
            return Task.FromResult(ToolOutcome.Error($"{path}: no language definition covers this file; read it instead"));
        }

        var from = ToolInput.Int(input, "start_line") ?? 1;
        var to = ToolInput.Int(input, "end_line") ?? int.MaxValue;
        // Definitions that reach into the range keep their place: the type around a member stays.
        var shown = file.Definitions.Where(d => d.EndLine >= from && d.Line <= to).ToList();
        if (shown.Count == 0)
        {
            return Task.FromResult(ToolOutcome.Ok($"{path}: no definitions found{(from > 1 || to < int.MaxValue ? $" in lines {from}-{to}" : "")}"));
        }

        var text = new StringBuilder();
        // One answer holds the outline whole: lines get shorter rather than the answer cut.
        foreach (var line in Outlines.Code(file.Definitions, lineChars, from, to, ToolOutcome.MaxChars).Take(MaxLines))
        {
            text.Append(line).Append('\n');
        }

        if (shown.Count > MaxLines)
        {
            var next = shown[MaxLines].Line;
            text.Append($"[{shown.Count - MaxLines} more; the rest starts at line {next}: call again with start_line {next}]\n");
        }

        text.Append($"[read a definition whole with its doc comment: {Outlines.ReadCall(path, "symbol", Outlines.Leaf(shown).Qualified)}]\n");

        return Task.FromResult(ToolOutcome.Ok(text.ToString()));
    }
}
