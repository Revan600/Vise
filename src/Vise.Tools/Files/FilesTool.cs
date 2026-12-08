using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Tools.Files;

/// <param name="trees">Workspace-relative mount paths of the read-only reference trees: a listing of the workspace says they are there.</param>
public sealed class FilesTool(IWorkspaceFiles files, IReadOnlyCollection<string>? trees = null) : ITool
{
    public const int MaxResults = 500;
    private readonly IReadOnlyList<string> trees = [.. (trees ?? [])
        .Select(t => t.Replace('\\', '/').Trim('/'))
        .Where(t => t.Length > 0)
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)];

    public ToolSchema Schema { get; } = new(
        "files",
        $"List files whose path matches a glob (for example src/**/*.cs, or *Tests.cs for that name in any folder); at most {MaxResults}. "
        + "path limits it to a folder, including read-only mounted trees; a folder without a glob lists everything in it.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "glob":{"type":"string"},
              "path":{"type":"string"}}}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var under = files.Normalize(ToolInput.String(input, "path"));
        var glob = ToolInput.String(input, "glob") is { Length: > 0 } g ? g : null;
        if (glob is null && under.Length == 0)
        {
            throw new ToolInputException("glob or path is required");
        }

        var prefix = under.Length == 0 ? "" : under.TrimEnd('/') + "/";
        var mountsUnder = under.Length == 0
            ? []
            : trees.Where(t => t.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (glob is null && mountsUnder.Count > 0)
        {
            var local = files.DirectoryExists(under)
                ? files.Files(under).TakeWhile(p => !mountsUnder.Any(m => TreeMount.IsUnder(p, m))).Order(StringComparer.Ordinal).ToList()
                : [];
            if (local.Count == 0)
            {
                return Task.FromResult(ToolOutcome.Ok("Read-only reference trees (read, grep and the code tools take these paths):\n"
                    + string.Join('\n', mountsUnder.Select(m => $"{m}/"))));
            }

            var listed = string.Join('\n', local.Take(MaxResults));
            if (local.Count > MaxResults)
            {
                listed += $"\n[{local.Count - MaxResults} more; narrow the glob or the path]";
            }

            listed += $"\n[also readable, not listed above: read-only mounts {string.Join(", ", mountsUnder)} (files with path <mount>)]";
            return Task.FromResult(ToolOutcome.Ok(listed));
        }

        if (under.Length > 0 && !files.DirectoryExists(under))
        {
            return Task.FromResult(ToolOutcome.Error($"no folder {under}"));
        }

        // A glob matches the path from the workspace root or from the folder asked for.
        var takes = glob is null ? null : Glob.Matcher(glob);
        var matches = files.Files(under)
            .Where(p => takes is null || takes(p) || (p.StartsWith(prefix, StringComparison.Ordinal) && takes(p[prefix.Length..])))
            .Order(StringComparer.Ordinal).ToList();
        var text = matches.Count == 0 ? "no files match" : string.Join('\n', matches.Take(MaxResults));
        if (matches.Count > MaxResults)
        {
            text += $"\n[{matches.Count - MaxResults} more; narrow the glob or the path]";
        }

        if (under.Length == 0 && trees.Count > 0)
        {
            text += $"\n[also readable, not listed above: read-only mounts {string.Join(", ", trees)} (files with path <mount>)]";
        }

        return Task.FromResult(ToolOutcome.Ok(text));
    }
}
