using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.Tools.Files;

namespace Vise.Tools.Code;

/// <summary>
/// Every place that changes a field or variable, the function each sits in, and where those functions are called: a rule
/// about a timer, counter or state holds only when every writer is known, not only the code that counts it down.
/// </summary>
public sealed class WritersTool(IWorkspaceFiles files, CodeIndex index) : ITool
{
    public ToolSchema Schema { get; } = new(
        "writers",
        "Where a field or variable is changed (assigned, compound-assigned, indexed and assigned, incremented), the function each change "
        + "sits in, and where those functions are called; callers of a short wrapper are listed under it. Use it before you state a rule "
        + "about a timer, counter, flag or state: the rule holds only with all its writers known. A qualified name (Player.level) narrows "
        + "as refs does; path limits it to a file or folder (ext/<tree> for a reference tree).",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "name":{"type":"string","description":"A name, or a qualified name."},
              "path":{"type":"string","description":"Only under this file or folder; default the whole workspace."}},
             "required":["name"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var name = ToolInput.RequiredString(input, "name");
        var under = ToolInput.String(input, "path") is { Length: > 0 } path ? files.Normalize(path) : "";
        return Task.FromResult(ToolOutcome.Ok(new Writers(index).Report(name, new CardScope(under), cancellationToken)));
    }
}
