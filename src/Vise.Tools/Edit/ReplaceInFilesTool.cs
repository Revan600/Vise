using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Tools.Edit;

/// <summary>One replacement across the files a glob names (exact text, or a regular expression when asked); each file keeps its encoding and line endings.</summary>
public sealed class ReplaceInFilesTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    public const int MaxFiles = 200;
    private const int SnippetFiles = 5;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

    public ToolSchema Schema { get; } = new(
        "replace_in_files",
        $"Apply one replacement to every file a glob matches (at most {MaxFiles} files; a glob without a slash matches file names in any "
        + "folder): old_string is exact text, every occurrence in each file is replaced. With regex true, old_string is a .NET regular "
        + "expression and $1 or ${name} in new_string refer to its groups. path limits it to a folder. Reports per file, with the changed "
        + $"lines of the first {SnippetFiles} files as edit shows them; dry_run true only counts.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "glob":{"type":"string","description":"Files to change, for example src/**/*.cs or *.yaml"},
              "old_string":{"type":"string"},
              "new_string":{"type":"string"},
              "regex":{"type":"boolean"},
              "path":{"type":"string"},
              "dry_run":{"type":"boolean"}},
             "required":["glob","old_string","new_string"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var asRegex = ToolInput.Bool(input, "regex");
        if (ToolInput.String(input, "new_string") is not { } given)
        {
            return Task.FromResult(ToolOutcome.Error("new_string is required (an empty string removes the text)"));
        }

        // Files are read with bare line feeds: exact text is taken the same way.
        var oldText = asRegex ? ToolInput.RequiredString(input, "old_string") : Lf(ToolInput.RequiredString(input, "old_string"));
        var newText = asRegex ? given : Lf(given);
        Regex regex;
        try
        {
            regex = new Regex(asRegex ? oldText : Regex.Escape(oldText), RegexOptions.Multiline | RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException e)
        {
            return Task.FromResult(ToolOutcome.Error($"bad pattern: {e.Message}"));
        }

        // Exact text is put in as given: $ in it is no group reference.
        var replacement = asRegex ? newText : newText.Replace("$", "$$", StringComparison.Ordinal);
        var dryRun = ToolInput.Bool(input, "dry_run");
        var under = files.Normalize(ToolInput.String(input, "path"));
        if (under.Length > 0 && !files.DirectoryExists(under))
        {
            return Task.FromResult(ToolOutcome.Error($"no folder {under}"));
        }

        var takes = Glob.Matcher(ToolInput.RequiredString(input, "glob"));
        var targets = files.Files(under).Where(takes).Order(StringComparer.Ordinal).ToList();
        if (targets.Count > MaxFiles)
        {
            return Task.FromResult(ToolOutcome.Error($"the glob matches {targets.Count} files; at most {MaxFiles}, narrow it or give a path"));
        }

        var report = new StringBuilder();
        var snippets = new StringBuilder();
        var total = 0;
        var changed = 0;
        var refused = 0;
        try
        {
            foreach (var path in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var content = files.Read(path);
                if (BinaryContent.Is(content))
                {
                    continue;
                }

                var decoded = text.DecodeText(content);
                var matches = regex.Matches(decoded.Text);
                if (matches.Count == 0)
                {
                    continue;
                }

                total += matches.Count;
                changed++;
                if (dryRun)
                {
                    report.Append(path).Append(": ").Append(matches.Count).Append('\n');
                    continue;
                }

                var after = regex.Replace(decoded.Text, replacement);
                try
                {
                    files.Write(path, SourceText.Encode(after, decoded));
                }
                catch (EncodingMismatchException e)
                {
                    report.Append(path).Append(": not changed, ").Append(e.Message).Append('\n');
                    changed--;
                    total -= matches.Count;
                    refused++;
                    continue;
                }

                report.Append(path).Append(": ").Append(matches.Count).Append(EditReport.Check(path, after)).Append('\n');
                if (changed <= SnippetFiles)
                {
                    snippets.Append("--- ").Append(path).Append('\n').Append(EditReport.Snippet(after, Landed(matches, replacement))).Append('\n');
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return Task.FromResult(ToolOutcome.Error("the regular expression took too long; make it simpler or use exact text"));
        }

        if (total == 0)
        {
            return refused > 0
                ? Task.FromResult(ToolOutcome.Error($"nothing was changed: the text is in {refused} file(s) that could not be written\n{report}"))
                : Task.FromResult(ToolOutcome.Ok($"old_string occurs in none of the {targets.Count} matching files"));
        }

        var head = dryRun
            ? $"dry run: would change {total} occurrences in {changed} of {targets.Count} files\n"
            : $"changed {total} occurrences in {changed} of {targets.Count} files\n";
        return Task.FromResult(ToolOutcome.Ok(head + report + (snippets.Length > 0 ? "\n" + snippets : "")));
    }

    // Where each replacement starts in the new text: matches shift by the length change of those before.
    private static List<(int Start, int Length)> Landed(MatchCollection matches, string replacement)
    {
        var changes = new List<(int, int)>();
        var shift = 0;
        foreach (Match match in matches)
        {
            var length = match.Result(replacement).Length;
            changes.Add((match.Index + shift, length));
            shift += length - match.Length;
        }

        return changes;
    }

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
