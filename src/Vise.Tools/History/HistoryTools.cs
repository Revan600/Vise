using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Vcs;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.History;

/// <summary>Why lines are as they are: the commit that last changed each run of lines, with its whole message.</summary>
public sealed class WhyTool(IWorkspaceFiles files, IVcs vcs, string revision) : ITool
{
    public const int MaxLines = 200;
    private const int MaxMessages = 8;
    private const int MaxMessageChars = 1_500;

    public ToolSchema Schema { get; } = new(
        "why",
        $"Why lines exist: who last changed each run of lines of a file, with the commit, its date and subject (blame), then each "
        + $"commit's whole message; lines not in the history yet say so. At most {MaxLines} lines per call.",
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
        var asked = ToolInput.Int(input, "end_line") ?? start;
        if (asked < start)
        {
            return ToolOutcome.Error($"end_line {asked} is before start_line {start}");
        }

        var end = Math.Min(Math.Min(lines, asked), start + MaxLines - 1);
        if (start > lines)
        {
            return ToolOutcome.Error($"{path} has {lines} lines");
        }

        var blame = await vcs.BlameAsync(revision, path, content, start, end, cancellationToken);
        var text = new StringBuilder();
        var commits = new List<string>();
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
                .Append(first.Revision is null ? "not in the history yet (the work)" : $"{History.Short(first.Revision)} {first.Date} {first.Author}: {first.Summary}")
                .Append('\n');
            if (first.Revision is { } commit && !commits.Contains(commit))
            {
                commits.Add(commit);
            }
        }

        await AppendMessagesAsync(commits, text, cancellationToken);
        return ToolOutcome.Ok(text.ToString());
    }

    private async Task AppendMessagesAsync(List<string> commits, StringBuilder text, CancellationToken cancellationToken)
    {
        foreach (var commit in commits.Take(MaxMessages))
        {
            var message = (await vcs.CommitAsync(commit, cancellationToken)).Message;
            // A subject alone says nothing the runs above did not.
            if (!message.Contains('\n', StringComparison.Ordinal))
            {
                continue;
            }

            var shown = message.Length <= MaxMessageChars ? message : message[..MaxMessageChars] + "...";
            text.Append($"\n{History.Short(commit)}:\n  ").Append(shown.Replace("\n", "\n  ", StringComparison.Ordinal)).Append('\n');
        }

        if (commits.Count > MaxMessages)
        {
            text.Append($"\n[{commits.Count - MaxMessages} more commits; commit_info gives each one's message]\n");
        }
    }
}

public sealed class LogSearchTool(IVcs vcs, string revision) : ITool
{
    public const int MaxEntries = 50;

    public ToolSchema Schema { get; } = new(
        "log_search",
        $"Commits of the base's history, newest first (at most {MaxEntries}): those that added or removed a text (when a line came or "
        + "went), touching a path, or whose message matches a regular expression; the filters combine.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "text":{"type":"string","description":"Exact text whose number of occurrences the commit changed."},
              "path":{"type":"string"},
              "pattern":{"type":"string","description":"Regular expression over commit messages, case ignored."},
              "limit":{"type":"integer"}}}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(ToolInput.Int(input, "limit") ?? 20, 1, MaxEntries);
        var entries = await vcs.LogAsync(
            revision, History.Path(ToolInput.String(input, "path")), ToolInput.String(input, "pattern"), ToolInput.String(input, "text"), limit, cancellationToken);
        return entries.Count == 0 ? ToolOutcome.Ok("no commit matches") : ToolOutcome.Ok(History.Lines(entries));
    }
}

/// <summary>One commit in full; for a branch or the base, its latest commits too; for one file, its diff.</summary>
/// <param name="files">Names a path as the workspace does and keeps the diff of a hidden file out of sight.</param>
/// <param name="diffs">Tried in order; the first that can diff a file shows its diff.</param>
public sealed partial class CommitInfoTool(IWorkspaceFiles files, IVcs vcs, string revision, IReadOnlyList<IDiffHandler> diffs) : ITool
{
    public const int RecentCommits = 15;
    private const int MaxFiles = 100;
    private const int MaxBranches = 10;
    private const int MaxMessageChars = ToolOutcome.MaxChars / 2;

    public ToolSchema Schema { get; } = new(
        "commit_info",
        "One commit: message, author, date, branches and the files it changed with lines added and removed. revision is a commit "
        + $"hash (6 to 40 hex digits), or base (the base of this work), HEAD or a branch: then its latest {RecentCommits} commits follow. "
        + "With path, the diff the commit made to that file instead of the files and commits.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{"revision":{"type":"string"},"path":{"type":"string"}},"required":["revision"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var asked = ToolInput.String(input, "revision") is { Length: > 0 } r ? r : ToolInput.RequiredString(input, "commit");
        var reference = asked.Equals("base", StringComparison.OrdinalIgnoreCase) || asked.Equals("HEAD", StringComparison.OrdinalIgnoreCase) ? revision : asked;
        var path = ToolInput.String(input, "path") is { Length: > 0 } p ? files.Normalize(p) : null;
        if (path is not null && files.Hidden(path))
        {
            return ToolOutcome.Error($"no file {path}");
        }

        CommitInfo commit;
        IReadOnlyList<string> branches;
        try
        {
            commit = await vcs.CommitAsync(reference, cancellationToken);
            branches = await vcs.BranchesWithAsync(commit.Revision, cancellationToken);
        }
        catch (VcsException e)
        {
            return ToolOutcome.Error(e.Message);
        }

        var text = new StringBuilder($"{commit.Revision} {commit.Date} {commit.Author}\n");
        if (branches.Count > 0)
        {
            text.Append("Branches: ").Append(string.Join(", ", branches.Take(MaxBranches)))
                .Append(branches.Count > MaxBranches ? $" and {branches.Count - MaxBranches} more" : "").Append('\n');
        }

        // The message takes at most half an answer, so the files or the diff always have room.
        var message = AnswerCut.Within(commit.Message, MaxMessageChars, $"the message is cut at {MaxMessageChars} of {commit.Message.Length} characters");
        text.Append('\n').Append(message.TrimEnd('\n')).Append("\n\n");
        if (path is not null)
        {
            CommitFile? change;
            try
            {
                change = await vcs.CommitFileAsync(commit.Revision, path, cancellationToken);
            }
            catch (VcsException e)
            {
                return ToolOutcome.Error(e.Message);
            }

            if (change is not null)
            {
                var diff = diffs.First(h => h.CanDiff(path, change.Before, change.After)).Diff(path, change.Before, change.After);
                var room = ToolOutcome.MaxChars - text.Length;
                return ToolOutcome.Ok(text.Append(diff.Length == 0
                    ? $"{path}: no line changed, only its name or mode\n"
                    : AnswerCut.Within(diff, room, $"the diff is cut at {room} of {diff.Length} characters")).ToString());
            }

            text.Append($"The commit did not change {path}.\n\n");
        }

        text.Append($"Files ({commit.Files.Count}):\n");
        foreach (var file in commit.Files.Take(MaxFiles))
        {
            text.Append(file).Append('\n');
        }

        if (commit.Files.Count > MaxFiles)
        {
            text.Append($"[{commit.Files.Count - MaxFiles} more files]\n");
        }

        if (!Hash().IsMatch(asked))
        {
            var recent = await vcs.LogAsync(commit.Revision, null, null, null, RecentCommits, cancellationToken);
            text.Append($"\nLatest {recent.Count} commits of {asked}:\n").Append(History.Lines(recent));
        }

        return ToolOutcome.Ok(text.ToString());
    }

    [GeneratedRegex(@"\A[0-9a-fA-F]{6,40}\z")]
    private static partial Regex Hash();
}

internal static class History
{
    private const int ShortLength = 10;

    public static string Short(string revision) => revision.Length > ShortLength ? revision[..ShortLength] : revision;

    /// <summary>A path as the history names it: forward slashes, from the root, without <c>./</c>.</summary>
    public static string? Path(string? path) =>
        path is null ? null : string.Join('/', path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."));

    public static string Lines(IEnumerable<LogEntry> entries) => string.Concat(entries.Select(e => $"{Short(e.Revision)} {e.Date} {e.Author}: {e.Subject}\n"));
}
