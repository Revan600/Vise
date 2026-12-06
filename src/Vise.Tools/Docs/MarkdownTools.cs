using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;

namespace Vise.Tools.Docs;

public sealed class MarkdownOutlineTool(IWorkspaceFiles files, SourceText? decoder = null, ReadOptions? options = null) : ITool
{
    public const int MaxHeadings = 300;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;
    private readonly int lineChars = (options ?? new ReadOptions()).OutlineLineChars;

    public ToolSchema Schema { get; } = new(
        "md_outline",
        $"Headings of a Markdown file outside code blocks, each with the lines and size of its section; at most {MaxHeadings}.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {path}"));
        }

        var headings = MarkdownSections.Outline(text.DecodeText(files.Read(path)).Text);
        if (headings.Count == 0)
        {
            return Task.FromResult(ToolOutcome.Ok($"{path} has no headings"));
        }

        var output = new StringBuilder();
        foreach (var h in headings.Take(MaxHeadings))
        {
            output.Append(Outlines.Heading(h, lineChars)).Append('\n');
        }

        if (headings.Count > MaxHeadings)
        {
            output.Append($"[{headings.Count - MaxHeadings} more headings]\n");
        }

        return Task.FromResult(ToolOutcome.Ok(output.ToString()));
    }
}

public sealed class MarkdownSectionTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    public const int MaxLines = 400;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "md_section",
        $"The text under one heading of a Markdown file, up to the next heading of the same or a higher level; at most {MaxLines} lines.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "heading":{"type":"string","description":"The heading's title, without the # marks."}},
             "required":["path","heading"]}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {path}"));
        }

        var heading = ToolInput.RequiredString(input, "heading").TrimStart('#', ' ');
        var content = text.DecodeText(files.Read(path)).Text;
        if (MarkdownSections.Section(content, heading) is not { } section)
        {
            var known = string.Join(" | ", MarkdownSections.Outline(content).Take(40).Select(h => h.Title));
            return Task.FromResult(ToolOutcome.Error($"{path} has no heading '{heading}'; its headings: {known}"));
        }

        var lines = TextFiles.Lines(section);
        var shown = string.Join('\n', lines.Take(MaxLines));
        return Task.FromResult(ToolOutcome.Ok(lines.Length > MaxLines
            ? $"{shown}\n[{lines.Length - MaxLines} more lines; read the file by line ranges]\n"
            : shown + "\n") with { Shown = [path] });
    }
}
