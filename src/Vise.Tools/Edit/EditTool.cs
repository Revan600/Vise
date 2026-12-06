using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;

namespace Vise.Tools.Edit;

public sealed class EditTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "edit",
        "Replace text in a file. old_string must occur exactly once unless replace_all is true; include enough surrounding lines to make it unique.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "old_string":{"type":"string"},
              "new_string":{"type":"string"},
              "replace_all":{"type":"boolean"}},
             "required":["path","old_string","new_string"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {path}; create it with write"));
        }

        var decoded = text.DecodeText(files.Read(path));
        var content = decoded.Text;
        // The decoded text has bare line feeds unless the file mixes endings; encoding puts the file's own endings back.
        var oldText = Eol(ToolInput.RequiredString(input, "old_string"), decoded.LineEndings);
        var newText = Eol(ToolInput.String(input, "new_string") ?? "", decoded.LineEndings);
        var count = Count(content, oldText);
        if (count == 0)
        {
            return Task.FromResult(ToolOutcome.Error($"old_string not found in {path}; read the file and copy the text exactly"));
        }

        var all = input["replace_all"]?.ToString() == "true";
        if (count > 1 && !all)
        {
            return Task.FromResult(ToolOutcome.Error($"old_string occurs {count} times in {path}; add surrounding lines or set replace_all"));
        }

        try
        {
            files.Write(path, SourceText.Encode(all ? content.Replace(oldText, newText, StringComparison.Ordinal) : ReplaceOnce(content, oldText, newText), decoded));
        }
        catch (EncodingMismatchException e)
        {
            return Task.FromResult(ToolOutcome.Error($"{path} was not changed: {e.Message}"));
        }

        return Task.FromResult(ToolOutcome.Ok($"edited {path} ({count} replacement{(count == 1 ? "" : "s")})"));
    }

    private static string Eol(string text, LineEndings endings) =>
        endings == LineEndings.Mixed ? text : text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string ReplaceOnce(string text, string oldText, string newText)
    {
        var at = text.IndexOf(oldText, StringComparison.Ordinal);
        return string.Concat(text.AsSpan(0, at), newText, text.AsSpan(at + oldText.Length));
    }
}
