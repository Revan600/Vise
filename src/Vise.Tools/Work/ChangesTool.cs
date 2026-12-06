using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Work;

public sealed class ChangesTool(IWorkChanges work) : ITool
{
    private const string FileHeader = "diff --git a/";

    public ToolSchema Schema { get; } = new(
        "changes",
        "What your work changes against the base: the changed and new files with lines added and removed, then the unified diff. path "
        + "limits it to one file or folder.",
        (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""")!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = ToolInput.String(input, "path") is { Length: > 0 } asked
            ? string.Join('/', asked.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."))
            : null;
        var diff = work.Diff(path);
        if (diff.Length == 0)
        {
            return Task.FromResult(ToolOutcome.Ok(path is null ? "no changes against the base" : $"no changes under {path} against the base"));
        }

        // The list of files takes at most half an answer, the diff what is left.
        var stat = Cut(Stat(diff), ToolOutcome.MaxChars / 2, "the list of files is cut; ask for one folder with path");
        var room = ToolOutcome.MaxChars - stat.Length;
        return Task.FromResult(ToolOutcome.Ok(stat + Cut(diff, room, $"the diff is cut at {room} of {diff.Length} characters; ask for one path")));
    }

    // At a line end when there is one in reach.
    private static string Cut(string text, int room, string note)
    {
        if (text.Length <= room)
        {
            return text;
        }

        var end = text.LastIndexOf('\n', Math.Max(0, room - 1));
        return text[..(end > 0 ? end : Math.Max(0, room))] + $"\n[{note}]\n";
    }

    // One line per file of the diff: its path and the lines it adds and removes.
    private static string Stat(string diff)
    {
        var text = new StringBuilder();
        var files = 0;
        string? file = null;
        int added = 0, removed = 0;
        var inHunk = false;
        void Flush()
        {
            if (file is not null)
            {
                files++;
                text.Append($"  {file} +{added} -{removed}\n");
            }
        }

        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith(FileHeader, StringComparison.Ordinal))
            {
                Flush();
                var end = line.IndexOf(" b/", StringComparison.Ordinal);
                file = end > FileHeader.Length ? line[FileHeader.Length..end] : line[FileHeader.Length..];
                (added, removed, inHunk) = (0, 0, false);
            }
            else if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                inHunk = true;
            }
            // Inside a hunk "+++x" is an added line "++x"; before it, the file header.
            else if (inHunk && line.StartsWith('+'))
            {
                added++;
            }
            else if (inHunk && line.StartsWith('-'))
            {
                removed++;
            }
        }

        Flush();
        return $"Changed files ({files}):\n{text}\n";
    }
}
