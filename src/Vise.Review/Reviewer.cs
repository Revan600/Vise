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
    private static readonly string[] Further = ["more", "targets"];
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
            foreach (var target in Further.SelectMany(k => (input[k] as JsonArray)?.OfType<JsonObject>() ?? []).Prepend(input))
            {
                if (target["path"]?.ToString() is { Length: > 0 } path)
                {
                    opened.Add(Plain(path));
                }
            }
        }
    }

    // A path as the work names it: forward slashes, from the root, without "./".
    private static string Plain(string path) =>
        string.Join('/', path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."));

    private sealed class Noting(ITool tool, ReadTracker tracker) : ITool
    {
        public ToolSchema Schema => tool.Schema;

        public ToolAccess Access => tool.Access;

        public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
        {
            // Only a call that worked opened anything: a read of a missing file proves no reading.
            var outcome = await tool.InvokeAsync(input, cancellationToken);
            if (!outcome.IsError)
            {
                tracker.Note(input);
            }

            return outcome;
        }
    }
}
