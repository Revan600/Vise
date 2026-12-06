using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;

namespace Vise.Tools.Registry;

/// <summary>A tool whose description the project replaced or extended.</summary>
public sealed class DescribedTool(ITool inner, ToolText text) : ITool
{
    public ToolSchema Schema { get; } = inner.Schema with
    {
        Description = (text.Description ?? inner.Schema.Description) + (text.Note is { Length: > 0 } note ? " " + note : ""),
    };

    public ToolAccess Access => inner.Access;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken) => inner.InvokeAsync(input, cancellationToken);
}
