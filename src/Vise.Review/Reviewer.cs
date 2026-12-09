using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;

namespace Vise.Review;

/// <summary>What is wrong with a reviewer's reply, given the files it opened; empty when the reply is taken.</summary>
public delegate IReadOnlyList<string> ReviewCheck(string reply, IReadOnlySet<string> opened);

/// <param name="Unresolved">Problems the reviewer still had when its retries ran out; empty for a usable review.</param>
public sealed record ReviewReply(string Text, IReadOnlyList<string> Unresolved, double CostUsd, int Steps);

/// <summary>Per-round options for <see cref="IReviewer"/>: conversation continuation and preloaded lines.</summary>
/// <param name="Continue">Continue the previous round's blind review conversation instead of starting fresh.</param>
/// <param name="Shown">Numbered lines already shown in the task prompt (avoids redundant re-reads).</param>
/// <param name="OpenedFiles">Workspace paths whose actual code lines were already shown in the task prompt.</param>
/// <param name="PreloadNote">Optional diagnostic note recorded in the reviewer's journal.</param>
public sealed record ReviewRunOptions(
    bool Continue = false,
    IReadOnlyList<ShownLines>? Shown = null,
    IReadOnlyList<string>? OpenedFiles = null,
    string? PreloadNote = null);

/// <summary>Runs one review conversation: a model with read-only tools, its replies checked and sent back until taken.</summary>
public interface IReviewer
{
    Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, CancellationToken cancellationToken);

    Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, ReviewRunOptions options, CancellationToken cancellationToken) =>
        ReviewAsync(task, check, cancellationToken);
}

/// <summary>
/// Wraps a reviewer's tools to note every file whose text a result showed, for the check that it read what the work
/// changed. A diff, an outline, a listing or a history shows no file's text: the tools say what they showed.
/// </summary>
public sealed class ReadTracker(IToolSet inner) : IToolSet
{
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

    public ITool? Find(string name) => inner.Find(name) is { } tool ? new Noting(tool, this) : null;

    /// <summary>Marks files whose numbered lines were already shown in the reviewer's prompt as opened.</summary>
    public void Seed(IEnumerable<string> paths)
    {
        lock (gate)
        {
            foreach (var path in paths)
            {
                opened.Add(Plain(path));
            }
        }
    }

    private void Note(IReadOnlyList<string> shown)
    {
        lock (gate)
        {
            foreach (var path in shown)
            {
                opened.Add(Plain(path));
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
            // A failed call showed nothing, whatever its result says.
            var outcome = await tool.InvokeAsync(input, cancellationToken);
            if (!outcome.IsError)
            {
                tracker.Note(outcome.Shown);
            }

            return outcome;
        }
    }
}
