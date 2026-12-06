using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;

namespace Vise.Tools.Edit;

/// <param name="inBase">Whether the base of the work has the file: replacing one of those by a small part of itself needs <c>overwrite</c>.</param>
public sealed class WriteTool(IWorkspaceFiles files, SourceText? decoder = null, Func<string, bool>? inBase = null) : ITool
{
    public const int MaxBytes = 1_000_000;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "write",
        "Create a file, or replace a whole file, with the given content. To change part of a file use edit. Replacing a file of the base "
        + "with less than half of its text needs overwrite true.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "content":{"type":"string"},
              "overwrite":{"type":"boolean"}},
             "required":["path","content"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (path.Length == 0 || files.DirectoryExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"'{path}' is a folder; write takes the path of a file"));
        }

        if (ToolInput.String(input, "content") is not { } content)
        {
            return Task.FromResult(ToolOutcome.Error("content is required (an empty file is content \"\")"));
        }

        if (Encoding.UTF8.GetByteCount(content) > MaxBytes)
        {
            return Task.FromResult(ToolOutcome.Error($"content is larger than {MaxBytes / 1_000_000} MB"));
        }

        var existed = files.FileExists(path);
        DecodedText? old = existed ? text.DecodeText(files.Read(path)) : null;
        // A file of the project replaced by a small part of itself is almost always a slip (a section meant, the whole file written).
        if (old is { } was && content.Length * 2 < was.Text.Length && !ToolInput.Bool(input, "overwrite") && inBase?.Invoke(path) == true)
        {
            var oldLines = TextFiles.Lines(was.Text).Length;
            var newLines = content.Length == 0 ? 0 : TextFiles.Lines(content).Length;
            return Task.FromResult(ToolOutcome.Error($"write would replace all {oldLines} lines of {path} with {newLines} line(s), less than half of it. "
                + "To change a part, use edit. To replace the whole file anyway, call write again with overwrite true. restore brings back the base's text."));
        }

        byte[] written;
        try
        {
            // A replaced file keeps its encoding and byte order mark; a new one is UTF-8.
            written = old is { } kept ? SourceText.Encode(content, kept) : SourceText.Utf8(content);
            files.Write(path, written);
        }
        catch (EncodingMismatchException e)
        {
            return Task.FromResult(ToolOutcome.Error($"{path} was not changed: {e.Message}"));
        }

        return Task.FromResult(ToolOutcome.Ok($"{(existed ? "replaced" : "created")} {path} ({EditReport.Size(written, text)})" + EditReport.Check(path, content)));
    }
}
