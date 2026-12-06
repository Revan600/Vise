using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;

namespace Vise.Review;

/// <summary>What is wrong with a reviewer's reply, given the files it opened; empty when the reply is taken.</summary>
public delegate IReadOnlyList<string> ReviewCheck(string reply, IReadOnlySet<string> opened);

/// <param name="Unresolved">Problems the reviewer still had when its retries ran out; empty for a usable review.</param>
public sealed record ReviewReply(string Text, IReadOnlyList<string> Unresolved, double CostUsd, int Steps);

/// <summary>Runs one review conversation: a model with read-only tools, its replies checked and sent back until taken.</summary>
public interface IReviewer
{
    Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, CancellationToken cancellationToken);
}

/// <summary>Wraps a reviewer's tools to note every file it opens, for the check that it read what the work changed.</summary>
public sealed class ReadTracker(IToolSet inner) : IToolSet
{
    private static readonly HashSet<string> Opening = ["read", "symbols", "why", "md_outline", "md_section", "yaml_outline", "changes"];
    private readonly HashSet<string> opened = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    public IReadOnlySet<string> Opened
    {
        get
        {
            lock (gate)
            {
                return opened.ToHashSet(StringComparer.Ordinal);
            }
        }
    }

    public IReadOnlyList<ToolSchema> Schemas => inner.Schemas;

    public ITool? Find(string name) => inner.Find(name) is { } tool && Opening.Contains(name) ? new Noting(tool, this) : inner.Find(name);

    private void Note(JsonObject input)
    {
        lock (gate)
        {
            if (input["path"]?.ToString() is { Length: > 0 } path)
            {
                opened.Add(path.Replace('\\', '/').TrimStart('/'));
            }

            foreach (var target in (input["targets"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                if (target["path"]?.ToString() is { Length: > 0 } targetPath)
                {
                    opened.Add(targetPath.Replace('\\', '/').TrimStart('/'));
                }
            }
        }
    }

    private sealed class Noting(ITool tool, ReadTracker tracker) : ITool
    {
        public ToolSchema Schema => tool.Schema;

        public ToolAccess Access => tool.Access;

        public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
        {
            tracker.Note(input);
            return tool.InvokeAsync(input, cancellationToken);
        }
    }
}
