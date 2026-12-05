using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Tools.Files;
using Vise.Tools.Sandbox;

namespace Vise.Tools.Edit;

public sealed class EditTool(WorkspaceSandbox sandbox) : ITool
{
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

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = sandbox.Resolve(ToolInput.RequiredString(input, "path"));
        if (!File.Exists(path))
        {
            return ToolOutcome.Error($"no file {sandbox.Relative(path)}; create it with write");
        }

        var content = await File.ReadAllTextAsync(path, cancellationToken);
        // The model writes \n; a file with \r\n keeps its own line endings.
        var crlf = content.Contains("\r\n", StringComparison.Ordinal);
        var oldText = Eol(ToolInput.RequiredString(input, "old_string"), crlf);
        var newText = Eol(ToolInput.String(input, "new_string") ?? "", crlf);
        var count = Count(content, oldText);
        if (count == 0)
        {
            return ToolOutcome.Error($"old_string not found in {sandbox.Relative(path)}; read the file and copy the text exactly");
        }

        var all = input["replace_all"]?.ToString() == "true";
        if (count > 1 && !all)
        {
            return ToolOutcome.Error($"old_string occurs {count} times in {sandbox.Relative(path)}; add surrounding lines or set replace_all");
        }

        await File.WriteAllTextAsync(path, all ? content.Replace(oldText, newText, StringComparison.Ordinal) : ReplaceOnce(content, oldText, newText), cancellationToken);
        return ToolOutcome.Ok($"edited {sandbox.Relative(path)} ({count} replacement{(count == 1 ? "" : "s")})");
    }

    private static string Eol(string text, bool crlf) =>
        crlf ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal) : text;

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
