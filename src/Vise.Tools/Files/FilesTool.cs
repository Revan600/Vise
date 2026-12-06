using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Tools.Files;

/// <param name="trees">Names of the read-only reference trees under <c>ext/</c>: a listing of the workspace says they are there.</param>
public sealed class FilesTool(IWorkspaceFiles files, IReadOnlyCollection<string>? trees = null) : ITool
{
    public const int MaxResults = 500;
    private const string External = "ext";
    private readonly IReadOnlyCollection<string> trees = trees ?? [];

    public ToolSchema Schema { get; } = new(
        "files",
        $"List files whose path matches a glob (for example src/**/*.cs, or *Tests.cs for that name in any folder); at most {MaxResults}. "
        + "path limits it to a folder, also in a reference tree (ext/<tree>/...); a folder without a glob lists everything in it.",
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

        if (under == External && glob is null && trees.Count > 0)
        {
            return Task.FromResult(ToolOutcome.Ok("Reference trees (read-only; read, grep and the code tools take ext/<tree>/... paths):\n"
                + string.Join('\n', trees.Order(StringComparer.Ordinal).Select(t => $"{External}/{t}/"))));
        }

        if (under.Length > 0 && !files.DirectoryExists(under))
        {
            return Task.FromResult(ToolOutcome.Error($"no folder {under}"));
        }

        // A glob matches the path from the workspace root or from the folder asked for.
        var takes = glob is null ? null : Glob.Matcher(glob);
        var prefix = under.Length == 0 ? "" : under.TrimEnd('/') + "/";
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
            text += $"\n[also readable, not listed above: reference trees {string.Join(", ", trees.Order(StringComparer.Ordinal).Select(t => $"{External}/{t}"))} (files with path {External}/<tree>)]";
        }

        return Task.FromResult(ToolOutcome.Ok(text));
    }
}
