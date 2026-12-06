using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Tools.Edit;

/// <summary>
/// Replaces exact text in files: one edit, or a series in one call (in this file or others), each answered on its own
/// with the changed lines as they now read; a failed one changes nothing and does not stop the rest.
/// </summary>
public sealed class EditTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    public const int MaxEdits = 12;
    private const int MaxHolders = 5;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "edit",
        "Replace exact text in a file. old_string must occur exactly once unless replace_all is true; include enough surrounding lines to "
        + "make it unique, and copy it as the file shows it (without line numbers). The answer shows the changed lines with three around, "
        + $"numbered as read numbers them, so there is no need to read the file again. Several edits you already know go in ONE call: list "
        + $"the further ones in more (up to {MaxEdits} in all, in this file or others).",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "old_string":{"type":"string"},
              "new_string":{"type":"string"},
              "replace_all":{"type":"boolean"},
              "more":{"type":"array","description":"Further edits applied in order after the first: each {old_string, new_string}, with path when it is another file (without it: this call's file) and replace_all when needed. Each is answered separately.",
                "items":{"type":"object","properties":{"path":{"type":"string"},"old_string":{"type":"string"},"new_string":{"type":"string"},"replace_all":{"type":"boolean"}},"required":["old_string","new_string"]}}},
             "required":["path","old_string","new_string"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        if (input["more"] is not JsonArray { Count: > 0 } more)
        {
            return Task.FromResult(One(input));
        }

        var parts = new List<JsonObject> { input };
        foreach (var item in more.OfType<JsonObject>())
        {
            var part = item.DeepClone().AsObject();
            if (ToolInput.String(part, "path") is not { Length: > 0 })
            {
                part["path"] = ToolInput.String(input, "path");
            }

            parts.Add(part);
        }

        var output = new StringBuilder();
        var failed = new List<int>();
        foreach (var (part, i) in parts.Take(MaxEdits).Select((p, i) => (p, i + 1)))
        {
            var outcome = One(part);
            output.Append($"\n\n[{i}] ").Append(outcome.IsError ? $"NOT APPLIED ({ToolInput.String(part, "path")}): {outcome.Content}" : outcome.Content);
            if (outcome.IsError)
            {
                failed.Add(i);
            }
        }

        var tried = Math.Min(parts.Count, MaxEdits);
        var done = tried - failed.Count;
        var head = $"{done} of {parts.Count} edits applied"
            + (failed.Count > 0 ? $"; not applied: {string.Join(", ", failed.Select(n => $"[{n}]"))} - they changed nothing, send only those again" : "")
            + (parts.Count > MaxEdits ? $"; {parts.Count - MaxEdits} beyond the {MaxEdits} of one call were not tried - send them in another call" : "");
        return Task.FromResult(done == 0 ? ToolOutcome.Error(head + output) : ToolOutcome.Ok(head + output));
    }

    private ToolOutcome One(JsonObject input)
    {
        var oldInput = ToolInput.String(input, "old_string") ?? "";
        if (ToolInput.String(input, "path") is not { Length: > 0 })
        {
            return ToolOutcome.Error(MissingPath(oldInput));
        }

        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return ToolOutcome.Error($"no file {path}; create it with write");
        }

        if (oldInput.Length == 0)
        {
            return ToolOutcome.Error("old_string is empty; to write a whole file use write");
        }

        var content = files.Read(path);
        if (BinaryContent.Is(content))
        {
            return ToolOutcome.Error($"{path} is binary; edit changes text files");
        }

        var decoded = text.DecodeText(content);
        var before = decoded.Text;
        // The decoded text has bare line feeds unless the file mixes endings; encoding puts the file's own endings back.
        var oldText = Eol(oldInput, decoded.LineEndings);
        if (ToolInput.String(input, "new_string") is not { } given)
        {
            return ToolOutcome.Error("new_string is required (an empty string removes the text)");
        }

        var newText = Eol(given, decoded.LineEndings);
        var count = Count(before, oldText);
        if (count == 0)
        {
            return ToolOutcome.Error($"old_string not found in {path}; {EditReport.NearMiss(before, oldText)}");
        }

        var all = ToolInput.Bool(input, "replace_all");
        if (count > 1 && !all)
        {
            return ToolOutcome.Error($"old_string occurs {count} times in {path}; add surrounding lines or set replace_all");
        }

        var after = all ? before.Replace(oldText, newText, StringComparison.Ordinal) : ReplaceOnce(before, oldText, newText);
        byte[] written;
        try
        {
            written = SourceText.Encode(after, decoded);
            files.Write(path, written);
        }
        catch (EncodingMismatchException e)
        {
            return ToolOutcome.Error($"{path} was not changed: {e.Message}");
        }

        return ToolOutcome.Ok($"edited {path} ({count} replacement{(count == 1 ? "" : "s")}; {EditReport.Size(written, text)})"
            + EditReport.Check(path, after) + EditReport.SameTextElsewhere(files, text, path, oldText)
            + "\n" + EditReport.Snippet(after, EditReport.Starts(before, oldText, newText, all), newText.Length));
    }

    // Some models drop path from a long edit call: the answer names the files that hold old_string, the edit is not guessed.
    private string MissingPath(string oldText)
    {
        var holders = oldText.Length == 0 ? [] : EditReport.Holding(files, text, oldText, MaxHolders);
        return holders.Count switch
        {
            0 => "path is required: edit takes path, old_string and new_string" + (oldText.Length == 0 ? "" : " (old_string as given is in no file of the workspace)"),
            1 => $"path is required: edit takes path, old_string and new_string. old_string occurs in {holders[0]}: call edit again with path \"{holders[0]}\"",
            _ => $"path is required: edit takes path, old_string and new_string. old_string occurs in: {string.Join(", ", holders)}; call edit again with the right path",
        };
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
