using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Text;
using Vise.Workspace;

namespace Vise.Tools.Files;

/// <summary>
/// Reads files with line numbers, several in one call; a large file read whole answers with its outline. Parts are added
/// while the answer stays within one result; the ones left out are named, never cut midway.
/// </summary>
public sealed class ReadTool(IWorkspaceFiles files, SourceText? decoder = null, CodeIndex? code = null, ReadOptions? options = null) : ITool
{
    public const int MaxLines = 400;
    public const int MaxTargets = 8;
    private const int MaxOutlineEntries = 300;
    private const int YamlOutlineDepth = 2;
    private const int SampleEvery = 40;
    private const int SampleChars = 140;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;
    private readonly int outlineOver = (options ?? new ReadOptions()).OutlineOverChars;
    private readonly int outlineLine = (options ?? new ReadOptions()).OutlineLineChars;
    private Dictionary<string, List<string>>? byName;

    public ToolSchema Schema { get; } = new(
        "read",
        $"Read a text file of the workspace with line numbers. Give start_line/end_line (1-based, inclusive) for a range; at most {MaxLines} "
        + "lines per file."
        + ((options ?? new ReadOptions()).OutlineOverChars is > 0 and var over
            ? $" A file over {over / 1000} KB read without a range returns its outline (definitions, YAML keys, Markdown headings) with line numbers instead of its text."
            : "")
        + $" Several independent reads go in ONE call: list the further files and ranges in more (up to {MaxTargets} in all).",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string","description":"Path relative to the workspace root."},
              "start_line":{"type":"integer"},
              "end_line":{"type":"integer"},
              "more":{"type":"array","description":"Further reads in the same call, each {path, start_line, end_line}.","items":{"type":"object","properties":{
                "path":{"type":"string"},"start_line":{"type":"integer"},"end_line":{"type":"integer"}},"required":["path"]}}}}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var targets = new List<JsonObject>();
        if (ToolInput.String(input, "path") is { Length: > 0 })
        {
            targets.Add(input);
        }

        foreach (var key in (string[])["more", "targets"])
        {
            if (input[key] is JsonArray list)
            {
                targets.AddRange(list.OfType<JsonObject>());
            }
        }

        if (targets.Count == 0)
        {
            throw new ToolInputException("path is required");
        }

        var output = new StringBuilder();
        var left = new List<string>();
        int shown = 0, failed = 0;
        var texts = new List<ShownLines>();
        var plain = true;
        byName = null;
        foreach (var (target, i) in targets.Select((t, i) => (t, i)))
        {
            if (i >= MaxTargets)
            {
                left.Add(Label(target));
                continue;
            }

            var part = new StringBuilder();
            var read = ReadOne(target, part, out var text, out var onlyLines);
            if (output.Length > 0 && output.Length + part.Length > ToolOutcome.MaxChars)
            {
                left.Add(Label(target));
                continue;
            }

            output.Append(output.Length > 0 ? "\n" : "").Append(part);
            shown++;
            failed += read ? 0 : 1;
            if (text is not null)
            {
                texts.Add(text);
            }

            plain &= onlyLines;
        }

        if (left.Count > 0)
        {
            output.Append($"\n[not done in this call (at most {MaxTargets} files and one answer's size): {string.Join("; ", left)}; ask for them in another call]\n");
        }

        // Every file this call answered for failed: that is an error, whatever was left for another call.
        return Task.FromResult(failed == shown ? ToolOutcome.Error(output.ToString())
            : ToolOutcome.Ok(output.ToString()) with
            {
                Shown = [.. texts.Select(t => t.Path).Distinct(StringComparer.Ordinal)], Lines = texts, LinesOnly = plain && left.Count == 0,
            });
    }

    /// <param name="shown">The lines the output shows; null for an outline or a failure.</param>
    /// <param name="onlyLines">The output is its lines and their header, nothing else to say (no failure, outline, other file or stop).</param>
    private bool ReadOne(JsonObject target, StringBuilder output, out ShownLines? shown, out bool onlyLines)
    {
        shown = null;
        onlyLines = false;
        var asked = files.Normalize(ToolInput.RequiredString(target, "path"));
        if (files.DirectoryExists(asked) && !files.FileExists(asked))
        {
            output.Append($"{(asked.Length == 0 ? "the root" : asked)} is a folder; files lists what is in it\n");
            return false;
        }

        var path = asked;
        if (!files.FileExists(path))
        {
            // A wrong folder with one file of that name in the workspace: read that file and say so.
            if (SameNameInstead(path) is not { } other)
            {
                output.Append($"no file {path}\n");
                return false;
            }

            output.Append($"[{path} does not exist; this is {other}]\n");
            path = other;
        }

        var content = files.Read(path);
        if (BinaryContent.Is(content))
        {
            output.Append($"{path} is binary\n");
            return false;
        }

        var decoded = text.DecodeText(content);
        var lines = TextFiles.Lines(decoded.Text);
        output.Append($"{path} ({lines.Length} lines, {content.Length} bytes{(decoded.IsUtf8 ? "" : $", {decoded.EncodingName}; edits keep it so")})\n");
        var ranged = target["start_line"] is not null || target["end_line"] is not null;
        if (!ranged && outlineOver > 0 && decoded.Text.Length > outlineOver)
        {
            var outline = Outline(path, decoded.Text, lines);
            output.Append($"[too big to read whole: its outline with line numbers follows; read the ranges you need with start_line and end_line, at most {MaxLines} lines a file]\n");
            foreach (var entry in outline.Take(MaxOutlineEntries))
            {
                output.Append(entry).Append('\n');
            }

            if (outline.Count > MaxOutlineEntries)
            {
                output.Append($"[{outline.Count - MaxOutlineEntries} more entries]\n");
            }

            return true;
        }

        var start = Math.Max(1, ToolInput.Int(target, "start_line") ?? 1);
        if (start > lines.Length)
        {
            output.Append($"{path} has {lines.Length} lines; start_line {start} is past its end\n");
            return false;
        }

        var askedEnd = Math.Min(lines.Length, ToolInput.Int(target, "end_line") ?? lines.Length);
        var end = Math.Min(askedEnd, start + MaxLines - 1);
        for (var n = start; n <= end; n++)
        {
            output.Append(n).Append('\t').Append(lines[n - 1]).Append('\n');
        }

        if (end < askedEnd)
        {
            output.Append($"[stopped at line {end}; read on with start_line {end + 1}]\n");
        }

        shown = new ShownLines(path, start, lines[(start - 1)..end]);
        onlyLines = path == asked && end == askedEnd;
        return true;
    }

    private string? SameNameInstead(string path)
    {
        byName ??= files.Files("").GroupBy(f => f[(f.LastIndexOf('/') + 1)..], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        return byName.TryGetValue(path[(path.LastIndexOf('/') + 1)..], out var same) && same.Count == 1 ? same[0] : null;
    }

    /// <summary>Lines with the file's definitions, keys or headings; else every 40th line.</summary>
    private List<string> Outline(string path, string content, string[] lines)
    {
        if (code?.File(path) is { Definitions.Count: > 0 } file)
        {
            return Outlines.Code(file.Definitions, outlineLine);
        }

        if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && MarkdownSections.Outline(content) is { Count: > 0 } headings)
        {
            return [.. headings.Select(h => Outlines.Heading(h, outlineLine))];
        }

        if (path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (YamlOutline.Of(content, YamlOutlineDepth) is { Count: > 0 } keys)
                {
                    return [.. keys.Select(e => $"{e.Line}\t{new string(' ', e.Depth * 2)}{e.Key}")];
                }
            }
            catch (YamlDotNet.Core.YamlException)
            {
                // Lines sampled below say where things are all the same.
            }
        }

        var sample = new List<string>();
        for (var i = 0; i < lines.Length; i += SampleEvery)
        {
            sample.Add($"{i + 1}\t{(lines[i].Length > SampleChars ? lines[i][..SampleChars] + "..." : lines[i])}");
        }

        return sample;
    }

    private static string Label(JsonObject target) =>
        ToolInput.String(target, "path") + (ToolInput.Int(target, "start_line") is { } s ? $":{s}-{ToolInput.Int(target, "end_line")}" : "");
}
