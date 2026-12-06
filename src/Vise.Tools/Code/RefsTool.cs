using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.Tools.Files;

namespace Vise.Tools.Code;

public sealed class RefsTool(IWorkspaceFiles files, CodeIndex index) : ITool
{
    public const int MaxResults = 200;
    private const int MaxLineChars = 200;

    public ToolSchema Schema { get; } = new(
        "refs",
        "Where a name is used: every occurrence as code, not in comments or strings. With a qualified name (Prices.Total) "
        + "occurrences with that qualifier, or inside that scope, come first marked exact; the rest match the name only, "
        + $"so a different thing with the same name may be among them. At most {MaxResults}.",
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
        var found = index.References(name, under, MaxResults + 1);
        if (found.Count == 0)
        {
            return Task.FromResult(ToolOutcome.Ok($"no occurrence of {name} in code"));
        }

        var qualified = name.Contains('.', StringComparison.Ordinal) || name.Contains("::", StringComparison.Ordinal);
        var text = new StringBuilder();
        foreach (var r in found.Take(MaxResults))
        {
            var line = r.Text.Length <= MaxLineChars ? r.Text : r.Text[..MaxLineChars] + "...";
            text.Append(r.Path).Append(':').Append(r.Line).Append(qualified ? r.Exact ? " exact: " : " name only: " : ": ").Append(line).Append('\n');
        }

        if (found.Count > MaxResults)
        {
            text.Append($"[more than {MaxResults}; narrow with path or a qualified name]\n");
        }

        return Task.FromResult(ToolOutcome.Ok(text.ToString()));
    }
}
