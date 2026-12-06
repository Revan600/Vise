using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.Tools.Files;

namespace Vise.Tools.Code;

public sealed class RefsTool(IWorkspaceFiles files, CodeIndex index) : ITool
{
    public ToolSchema Schema { get; } = new(
        "refs",
        "Where a name is used: every occurrence as code, not in comments or strings. With a qualified name (Prices.Total) "
        + "the exact ones come first, each saying why: it carries the qualifier, stands inside that scope, or its receiver is "
        + "declared with that type; the rest match the name only or show another type, or a call passes a number of arguments "
        + $"no definition takes. arguments keeps only calls passing that many. At most {Occurrences.MaxResults}.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "name":{"type":"string","description":"A name, or a qualified name."},
              "path":{"type":"string","description":"Only under this file or folder; default the whole workspace."},
              "arguments":{"type":"integer","description":"Only calls passing this many arguments."}},
             "required":["name"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken) =>
        Task.FromResult(Occurrences.List(files, index, input, writesOnly: false));
}

public sealed class WritersTool(IWorkspaceFiles files, CodeIndex index) : ITool
{
    public ToolSchema Schema { get; } = new(
        "writers",
        "Where a field or variable is changed: assigned (=, +=, := ...), indexed and assigned, or incremented; reads are left out. "
        + $"A qualified name (Player.level) narrows as refs does. At most {Occurrences.MaxResults}.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "name":{"type":"string","description":"A name, or a qualified name."},
              "path":{"type":"string","description":"Only under this file or folder; default the whole workspace."}},
             "required":["name"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken) =>
        Task.FromResult(Occurrences.List(files, index, input, writesOnly: true));
}

internal static class Occurrences
{
    public const int MaxResults = 200;
    private const int MaxLineChars = 200;

    public static ToolOutcome List(IWorkspaceFiles files, CodeIndex index, JsonObject input, bool writesOnly)
    {
        var name = ToolInput.RequiredString(input, "name");
        var under = ToolInput.String(input, "path") is { Length: > 0 } path ? files.Normalize(path) : "";
        var found = index.References(name, under, MaxResults + 1, ToolInput.Int(input, "arguments"), writesOnly);
        if (found.Count == 0)
        {
            return ToolOutcome.Ok(writesOnly ? $"nothing in code changes {name}" : $"no occurrence of {name} in code");
        }

        var qualified = name.Contains('.', StringComparison.Ordinal) || name.Contains("::", StringComparison.Ordinal);
        var text = new StringBuilder();
        foreach (var r in found.Take(MaxResults))
        {
            var line = r.Text.Length <= MaxLineChars ? r.Text : r.Text[..MaxLineChars] + "...";
            text.Append(r.Path).Append(':').Append(r.Line).Append(qualified ? $" {(r.Exact ? "exact" : "not exact")} ({r.Why}): " : ": ").Append(line).Append('\n');
        }

        if (found.Count > MaxResults)
        {
            text.Append($"[more than {MaxResults}; narrow with path or a qualified name]\n");
        }

        return ToolOutcome.Ok(text.ToString());
    }
}
