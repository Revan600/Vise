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
    /// <summary>The longest result the model gets; the loop cuts a longer one, and tools that gather several parts stop before it.</summary>
    public const int MaxChars = 40_000;

    /// <summary>Workspace files whose text this result shows (not an outline, a listing or a history): what its reader has read.</summary>
    public IReadOnlyList<string> Shown { get; init; } = [];

    public static ToolOutcome Ok(string content) => new(content, false);

    public static ToolOutcome Error(string message) => new(message, true);
}

public interface ITool
{
    ToolSchema Schema { get; }

    ToolAccess Access { get; }

    Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken);
}
