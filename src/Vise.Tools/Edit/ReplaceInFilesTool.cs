using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Tools.Edit;

/// <summary>One regular expression replaced across the files a glob names; each file keeps its encoding and line endings.</summary>
public sealed class ReplaceInFilesTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    public const int MaxFiles = 200;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "replace_in_files",
        $"Replace a regular expression in every file a glob matches (at most {MaxFiles} files); $1 and ${{name}} refer to groups. "
        + "With preview, nothing changes and the counts come back.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "glob":{"type":"string","description":"Files to change, for example src/**/*.cs"},
              "pattern":{"type":"string","description":".NET regular expression, matched per file (multiline)"},
              "replacement":{"type":"string"},
              "preview":{"type":"boolean"}},
             "required":["glob","pattern","replacement"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        Regex regex;
        try
        {
            regex = new Regex(ToolInput.RequiredString(input, "pattern"), RegexOptions.Multiline | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException e)
        {
            return Task.FromResult(ToolOutcome.Error($"bad pattern: {e.Message}"));
        }

        var replacement = ToolInput.String(input, "replacement") ?? "";
        var preview = input["preview"]?.ToString() == "true";
        var glob = Glob.ToRegex(ToolInput.RequiredString(input, "glob"));
        var targets = files.Files("").Where(p => glob.IsMatch(p)).Order(StringComparer.Ordinal).ToList();
        if (targets.Count > MaxFiles)
        {
            return Task.FromResult(ToolOutcome.Error($"the glob matches {targets.Count} files; at most {MaxFiles}, narrow it"));
        }

        var report = new StringBuilder();
        var total = 0;
        var refused = new List<string>();
        foreach (var path in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var content = files.Read(path);
            if (BinaryContent.Is(content))
            {
                continue;
            }

            var decoded = text.DecodeText(content);
            var count = regex.Count(decoded.Text);
            if (count == 0)
            {
                continue;
            }

            if (!preview)
            {
                try
                {
                    files.Write(path, SourceText.Encode(regex.Replace(decoded.Text, replacement), decoded));
                }
                catch (EncodingMismatchException e)
                {
                    refused.Add($"{path}: {e.Message}");
                    continue;
                }
            }

            total += count;
            report.Append(path).Append(": ").Append(count).Append('\n');
        }

        foreach (var line in refused)
        {
            report.Append("not changed, ").Append(line).Append('\n');
        }

        var verb = preview ? "would replace" : "replaced";
        return Task.FromResult(total == 0 && refused.Count == 0
            ? ToolOutcome.Ok($"no match in {targets.Count} file(s)")
            : ToolOutcome.Ok($"{verb} {total} match(es)\n{report}"));
    }
}
