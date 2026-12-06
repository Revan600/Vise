using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;

namespace Vise.Tools.Docs;

public sealed class YamlOutlineTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    public const int MaxEntries = 400;
    private const int DefaultDepth = 2;
    private const int MaxValueChars = 80;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "yaml_outline",
        $"Keys of a YAML file down to a depth (default {DefaultDepth}) with their lines and short values; list items show as [index]; "
        + $"at most {MaxEntries} entries.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "depth":{"type":"integer"}},
             "required":["path"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {path}"));
        }

        IReadOnlyList<YamlOutline.Entry> entries;
        try
        {
            entries = YamlOutline.Of(text.DecodeText(files.Read(path)).Text, Math.Max(1, ToolInput.Int(input, "depth") ?? DefaultDepth));
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            return Task.FromResult(ToolOutcome.Error($"{path} is not valid YAML at line {e.Start.Line}: {e.Message}"));
        }

        var output = new StringBuilder();
        foreach (var e in entries.Take(MaxEntries))
        {
            output.Append(e.Line).Append('\t').Append(new string(' ', e.Depth * 2)).Append(e.Key);
            if (e.Value is { } value)
            {
                output.Append(": ").Append(value.Length <= MaxValueChars ? value : value[..MaxValueChars] + "...");
            }

            output.Append('\n');
        }

        if (entries.Count > MaxEntries)
        {
            output.Append($"[{entries.Count - MaxEntries} more entries; lower the depth or read by line ranges]\n");
        }

        // Keys with their values are most of what a YAML file says.
        return Task.FromResult(ToolOutcome.Ok(output.Length == 0 ? $"{path} is empty" : output.ToString()) with { Shown = [path] });
    }
}
