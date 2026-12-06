using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Workspace;

namespace Vise.Tools.Files;

public sealed class GrepTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public const int MaxMatches = 200;
    private const int MaxLineChars = 300;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    public ToolSchema Schema { get; } = new(
        "grep",
        $"Search file contents with a regular expression; prints path:line: text, at most {MaxMatches} matches.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "pattern":{"type":"string","description":".NET regular expression"},
              "path":{"type":"string","description":"File or folder to search, relative to the workspace root; default the whole workspace."},
              "glob":{"type":"string","description":"Only files whose path matches, for example **/*.cs"},
              "ignore_case":{"type":"boolean"}},
             "required":["pattern"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        Regex regex;
        try
        {
            var options = input["ignore_case"]?.ToString() == "true" ? RegexOptions.IgnoreCase : RegexOptions.None;
            regex = new Regex(ToolInput.RequiredString(input, "pattern"), options | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException e)
        {
            return Task.FromResult(ToolOutcome.Error($"bad pattern: {e.Message}"));
        }

        var target = files.Normalize(ToolInput.String(input, "path"));
        var glob = ToolInput.String(input, "glob") is { Length: > 0 } g ? Glob.ToRegex(g) : null;
        var candidates = files.FileExists(target) ? [target] : files.Files(target);
        var output = new StringBuilder();
        var count = 0;
        foreach (var path in candidates.Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (glob is not null && !glob.IsMatch(path))
            {
                continue;
            }

            var content = files.Read(path);
            if (BinaryContent.Is(content))
            {
                continue;
            }

            var lines = TextFiles.Lines(text.DecodeText(content).Text);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!regex.IsMatch(lines[i]))
                {
                    continue;
                }

                if (++count > MaxMatches)
                {
                    output.Append($"[more than {MaxMatches} matches; narrow the pattern, path or glob]\n");
                    return Task.FromResult(ToolOutcome.Ok(output.ToString()));
                }

                var shown = lines[i].Length <= MaxLineChars ? lines[i] : lines[i][..MaxLineChars] + "...";
                output.Append(path).Append(':').Append(i + 1).Append(": ").Append(shown.Trim()).Append('\n');
            }
        }

        return Task.FromResult(ToolOutcome.Ok(count == 0 ? "no matches" : output.ToString()));
    }
}
