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

        var stat = Stat(diff);
        var room = ToolOutcome.MaxChars - stat.Length;
        return Task.FromResult(ToolOutcome.Ok(stat + (diff.Length <= room
            ? diff
            : diff[..diff.LastIndexOf('\n', room)] + $"\n[diff cut at {room} of {diff.Length} characters; ask for one path]\n")));
    }

    // One line per file of the diff: its path and the lines it adds and removes.
    private static string Stat(string diff)
    {
        var text = new StringBuilder();
        var files = 0;
        string? file = null;
        int added = 0, removed = 0;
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
                (added, removed) = (0, 0);
            }
            else if (line.StartsWith('+') && !line.StartsWith("+++", StringComparison.Ordinal))
            {
                added++;
            }
            else if (line.StartsWith('-') && !line.StartsWith("---", StringComparison.Ordinal))
            {
                removed++;
            }
        }

        Flush();
        return $"Changed files ({files}):\n{text}\n";
    }
}
