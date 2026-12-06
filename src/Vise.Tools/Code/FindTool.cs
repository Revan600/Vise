using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.CodeIntel;
using Vise.CodeIntel.Engine;
using Vise.Tools.Files;

namespace Vise.Tools.Code;

public sealed class FindTool(CodeIndex index) : ITool
{
    public const int MaxResults = 50;
    public const int MaxBodies = 3;
    public const int MaxBodyLines = 200;

    public ToolSchema Schema { get; } = new(
        "find",
        "Where a name is defined: path, lines, kind and qualified name. A qualified name (Prices.Total, game::Player::Attack) "
        + $"narrows the search. With body, the source of up to {MaxBodies} definitions comes back too.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "name":{"type":"string","description":"A name, or a qualified name."},
              "kind":{"type":"string","description":"Only this kind, such as class, function, method, field."},
              "body":{"type":"boolean","description":"Include the source of the definitions."}},
             "required":["name"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var name = ToolInput.RequiredString(input, "name");
        var found = index.Find(name, ToolInput.String(input, "kind"));
        if (found.Count == 0)
        {
            return Task.FromResult(ToolOutcome.Ok($"no definition of {name}; grep finds text that the definitions miss"));
        }

        var text = new StringBuilder();
        foreach (var at in found.Take(MaxResults))
        {
            text.Append(at.File.Path).Append(':').Append(at.Definition.Line).Append('-').Append(at.Definition.EndLine)
                .Append(' ').Append(at.Definition.Kind).Append(' ').Append(at.Definition.Qualified).Append(Arity(at.Definition)).Append('\n');
        }

        if (found.Count > MaxResults)
        {
            text.Append($"[{found.Count - MaxResults} more; qualify the name or give a kind]\n");
        }

        if (input["body"]?.ToString() == "true")
        {
            foreach (var at in found.Take(MaxBodies))
            {
                var lines = index.Text(at.File.Path)?.Split('\n') ?? [];
                var end = Math.Min(at.Definition.EndLine, at.Definition.Line + MaxBodyLines - 1);
                text.Append($"--- {at.File.Path}:{at.Definition.Line}-{end}\n");
                for (var line = at.Definition.Line; line <= end && line <= lines.Length; line++)
                {
                    text.Append(line).Append(": ").Append(lines[line - 1].TrimEnd('\r')).Append('\n');
                }
            }
        }

        return Task.FromResult(ToolOutcome.Ok(text.ToString()));
    }

    private static string Arity(Definition d) => d.MinArguments < 0
        ? ""
        : d.MaxArguments == int.MaxValue ? $" ({d.MinArguments}+ args)"
        : d.MinArguments == d.MaxArguments ? $" ({d.MinArguments} args)"
        : $" ({d.MinArguments}-{d.MaxArguments} args)";
}
