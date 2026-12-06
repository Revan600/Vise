using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Vcs;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.History;

/// <summary>Why lines are as they are: the commit that last changed each run of lines, with its message.</summary>
public sealed class WhyTool(IWorkspaceFiles files, IVcs vcs, string revision) : ITool
{
    public const int MaxLines = 200;

    public ToolSchema Schema { get; } = new(
        "why",
        $"Who last changed lines of a file and why: each run of lines with the commit, its date and subject (blame); lines not in "
        + $"the history yet say so. At most {MaxLines} lines per call.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "start_line":{"type":"integer"},
              "end_line":{"type":"integer"}},
             "required":["path","start_line"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return ToolOutcome.Error($"no file {path}");
        }

        var content = files.Read(path);
        var start = Math.Max(1, ToolInput.Int(input, "start_line") ?? 1);
        var lines = TextFiles.Lines(TextFiles.Decode(content)).Length;
        var end = Math.Min(Math.Min(lines, ToolInput.Int(input, "end_line") ?? start), start + MaxLines - 1);
        if (start > lines)
        {
            return ToolOutcome.Error($"{path} has {lines} lines");
        }

        var blame = await vcs.BlameAsync(revision, path, content, start, end, cancellationToken);
        var text = new StringBuilder();
        for (var i = 0; i < blame.Count;)
        {
            var first = blame[i];
            var last = first;
            while (i + 1 < blame.Count && blame[i + 1].Revision == first.Revision)
            {
                last = blame[++i];
            }

            i++;
            text.Append(first.Line == last.Line ? $"{first.Line}" : $"{first.Line}-{last.Line}").Append(": ")
                .Append(first.Revision is null ? "not in the history yet (the work)" : $"{first.Revision[..10]} {first.Date} {first.Author}: {first.Summary}")
                .Append('\n');
        }

        return ToolOutcome.Ok(text.ToString());
    }
}

public sealed class LogSearchTool(IVcs vcs, string revision) : ITool
{
    public const int MaxEntries = 50;

    public ToolSchema Schema { get; } = new(
        "log_search",
        $"Commits of the base's history, newest first: those touching a path, or whose message matches a regular expression; at most {MaxEntries}.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "pattern":{"type":"string","description":"Regular expression over commit messages, case ignored."},
              "limit":{"type":"integer"}}}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(ToolInput.Int(input, "limit") ?? 20, 1, MaxEntries);
        var entries = await vcs.LogAsync(revision, ToolInput.String(input, "path"), ToolInput.String(input, "pattern"), limit, cancellationToken);
        return entries.Count == 0
            ? ToolOutcome.Ok("no commit matches")
            : ToolOutcome.Ok(string.Concat(entries.Select(e => $"{e.Revision[..10]} {e.Date} {e.Author}: {e.Subject}\n")));
    }
}

public sealed class CommitInfoTool(IVcs vcs) : ITool
{
    private const int MaxFiles = 100;

    public ToolSchema Schema { get; } = new(
        "commit_info",
        "One commit of the history: its whole message and the files it changed.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{"revision":{"type":"string"}},"required":["revision"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        CommitInfo commit;
        try
        {
            commit = await vcs.CommitAsync(ToolInput.RequiredString(input, "revision"), cancellationToken);
        }
        catch (VcsException e)
        {
            return ToolOutcome.Error(e.Message);
        }

        var text = new StringBuilder($"{commit.Revision} {commit.Date} {commit.Author}\n\n{commit.Message}\n\n");
        foreach (var file in commit.Files.Take(MaxFiles))
        {
            text.Append(file).Append('\n');
        }

        if (commit.Files.Count > MaxFiles)
        {
            text.Append($"[{commit.Files.Count - MaxFiles} more files]\n");
        }

        return ToolOutcome.Ok(text.ToString());
    }
}
