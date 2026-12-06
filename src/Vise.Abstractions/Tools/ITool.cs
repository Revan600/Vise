using System.Text.Json.Nodes;

namespace Vise.Abstractions.Tools;

public enum ToolAccess
{
    Read,
    Write,
}

public sealed record ToolSchema(string Name, string Description, JsonObject InputSchema);

/// <summary>Numbered lines of a file a result shows: the number of the first and the text of each.</summary>
public sealed record ShownLines(string Path, int First, IReadOnlyList<string> Lines);

public sealed record ToolOutcome(string Content, bool IsError)
{
    /// <summary>The longest result the model gets; the loop cuts a longer one, and tools that gather several parts stop before it.</summary>
    public const int MaxChars = 40_000;

    /// <summary>Workspace files whose text this result shows (not an outline, a listing or a history): what its reader has read.</summary>
    public IReadOnlyList<string> Shown { get; init; } = [];

    /// <summary>The numbered lines this result shows, file by file: a later result showing the same lines need not repeat them.</summary>
    public IReadOnlyList<ShownLines> Lines { get; init; } = [];

    /// <summary>
    /// The result says nothing but its <see cref="Lines"/> and their headers: no error, outline, note or hint that a pointer
    /// to the lines would lose.
    /// </summary>
    public bool LinesOnly { get; init; }

    public static ToolOutcome Ok(string content) => new(content, false);

    public static ToolOutcome Error(string message) => new(message, true);
}

public interface ITool
{
    ToolSchema Schema { get; }

    ToolAccess Access { get; }

    Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken);
}
