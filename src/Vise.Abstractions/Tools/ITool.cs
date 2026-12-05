using System.Text.Json.Nodes;

namespace Vise.Abstractions.Tools;

public enum ToolAccess
{
    Read,
    Write,
}

public sealed record ToolSchema(string Name, string Description, JsonObject InputSchema);

public sealed record ToolOutcome(string Content, bool IsError)
{
    public static ToolOutcome Ok(string content) => new(content, false);

    public static ToolOutcome Error(string message) => new(message, true);
}

public interface ITool
{
    ToolSchema Schema { get; }

    ToolAccess Access { get; }

    Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken);
}
