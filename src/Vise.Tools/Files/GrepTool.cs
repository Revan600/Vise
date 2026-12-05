using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Tools.Sandbox;

namespace Vise.Tools.Files;

public sealed class GrepTool(WorkspaceSandbox sandbox) : ITool
{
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

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        Regex regex;
        try
        {
            var options = input["ignore_case"]?.ToString() == "true" ? RegexOptions.IgnoreCase : RegexOptions.None;
            regex = new Regex(ToolInput.RequiredString(input, "pattern"), options | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException e)
        {
            return ToolOutcome.Error($"bad pattern: {e.Message}");
        }

        var target = sandbox.Resolve(ToolInput.String(input, "path"));
        var glob = ToolInput.String(input, "glob") is { Length: > 0 } g ? Glob.ToRegex(g) : null;
        var files = File.Exists(target) ? [target] : sandbox.Files(target);
        var output = new StringBuilder();
        var count = 0;
        foreach (var file in files)
        {
            var relative = sandbox.Relative(file);
            if ((glob is not null && !glob.IsMatch(relative)) || TextFiles.IsBinary(file))
            {
                continue;
            }

            var number = 0;
            foreach (var line in await File.ReadAllLinesAsync(file, cancellationToken))
            {
                number++;
                if (!regex.IsMatch(line))
                {
                    continue;
                }

                if (++count > MaxMatches)
                {
                    output.Append($"[more than {MaxMatches} matches; narrow the pattern, path or glob]\n");
                    return ToolOutcome.Ok(output.ToString());
                }

                var shown = line.Length <= MaxLineChars ? line : line[..MaxLineChars] + "...";
                output.Append(relative).Append(':').Append(number).Append(": ").Append(shown.Trim()).Append('\n');
            }
        }

        return ToolOutcome.Ok(count == 0 ? "no matches" : output.ToString());
    }
}
