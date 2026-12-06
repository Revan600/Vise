using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.CodeIntel;
using Vise.Config.Project;
using Vise.Tools.Files;

namespace Vise.Cli.Running;

/// <summary>
/// What the brief names, read before the first step: files (<c>path</c>, <c>path:line</c>, <c>path:start-end</c>, or a
/// file name the workspace holds once) and the files of the tests it names in inline code. A range comes with 10 lines
/// around it (150 at most), a file as <c>read</c> answers it; in the brief's order while the text keeps within the budget.
/// Most early steps of a run otherwise read what the brief already named. A code map follows: what those lines use from
/// other files, by signature and line range, so the next reads go straight to a definition.
/// </summary>
internal static partial class Preload
{
    public const int MaxTargets = 12;
    private const int Around = 10;
    private const int MaxRangeLines = 150;

    /// <returns>The text for the task, the targets it holds, and the numbered lines it shows (the run need not show them again).</returns>
    public static async Task<(string Text, IReadOnlyList<string> Held, IReadOnlyList<ShownLines> Lines)> BuildAsync(
        string brief, ToolContext tools, ProjectConfig config, int budgetChars, CancellationToken cancellationToken)
    {
        var targets = new List<(string Path, int? Start, int? End)>();
        void Add(string path, int? start, int? end)
        {
            if (targets.Count < MaxTargets && !targets.Contains((path, start, end)))
            {
                targets.Add((path, start, end));
            }
        }

        Dictionary<string, List<string>>? byName = null;
        foreach (Match m in Named().Matches(brief))
        {
            var named = m.Groups["path"].Value;
            var (path, refused) = Existing(tools, named);
            if (path is null && !refused)
            {
                byName ??= tools.Files.Files("").GroupBy(f => f[(f.LastIndexOf('/') + 1)..], StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
                path = byName.TryGetValue(named[(named.LastIndexOf('/') + 1)..], out var same) && same.Count == 1 ? same[0] : null;
            }

            if (path is not null)
            {
                var start = Number(m.Groups["start"]);
                Add(path, start, Number(m.Groups["end"]) ?? start);
            }
        }

        foreach (var (_, file) in BaseCheck.NamedTests(brief, config, tools.Code))
        {
            Add(file, null, null);
        }

        var read = new ReadTool(tools.Files, tools.Text, tools.Code, config.Tools.Read);
        var text = new StringBuilder();
        var held = new List<string>();
        var left = new List<string>();
        var shown = new List<ShownLines>();
        var outlined = new List<string>();
        foreach (var (path, start, end) in targets)
        {
            var input = new JsonObject { ["path"] = path };
            var label = path;
            if (start is { } s)
            {
                var from = Math.Max(1, s - Around);
                // In long: a line number near int.MaxValue plus the margin would turn negative.
                var to = (int)Math.Min(Math.Max(end ?? s, s) + (long)Around, from + MaxRangeLines - 1L);
                input["start_line"] = from;
                input["end_line"] = to;
                label = $"{path}:{from}-{to}";
            }

            var outcome = await read.InvokeAsync(input, cancellationToken);
            if (outcome.IsError)
            {
                continue;
            }

            if (text.Length + outcome.Content.Length > budgetChars)
            {
                left.Add(label);
                continue;
            }

            text.Append("\n\n").Append(outcome.Content);
            held.Add(label);
            shown.AddRange(outcome.Lines);
            if (outcome.Lines.Count == 0)
            {
                // Too big to read whole: its outline stands for it.
                outlined.Add(path);
            }
        }

        if (held.Count == 0)
        {
            return ("", held, []);
        }

        var head = "# Read for you before your first step\n\nThe files, line ranges and test classes the brief names, as read answers them "
            + "(a range with 10 lines around it). The brief's line numbers may be older than the code; these are the current lines. "
            + "They are above you now: do not read them again."
            + (left.Count > 0 ? $" Left out, over the size budget: {string.Join(", ", left)}." : "");
        return (head + text + Map(tools.Code, shown, outlined, config.Prompts, config.Tools.Read.OutlineLineChars), held, shown);
    }

    // Whole files by rank while they fit; one that does not leaves room for smaller ones after it.
    /// <param name="outlined">Files shown by their outline: its signatures are what the map follows from them, and their definitions are no news.</param>
    private static string Map(CodeIndex code, List<ShownLines> shown, List<string> outlined, PromptsConfig prompts, int lineChars)
    {
        var budgetChars = prompts.PreloadMapChars;
        if (budgetChars <= 0 || shown.Count + outlined.Count == 0)
        {
            return "";
        }

        var sources = shown.GroupBy(s => s.Path, StringComparer.Ordinal).Select(g => (g.Key, string.Join('\n', g.SelectMany(s => s.Lines))))
            .Concat(outlined.Select(path => (path, string.Join('\n', code.File(path)?.Definitions.Select(d => d.Signature) ?? []))));
        var ranges = shown.Select(s => new ShownRange(s.Path, s.First, s.First + s.Lines.Count - 1))
            .Concat(outlined.Select(path => new ShownRange(path, 1, int.MaxValue))).ToList();
        var map = new StringBuilder();
        (string Path, string Symbol)? first = null;
        foreach (var file in CodeMap.Related(code, sources, ranges, prompts.PreloadMapCommonNames))
        {
            var block = new StringBuilder($"\n{file.Path} ({(code.Text(file.Path) is { } content ? TextFiles.Lines(content).Length : 0)} lines)\n");
            foreach (var line in Outlines.Code(file.Definitions, lineChars))
            {
                block.Append(line).Append('\n');
            }

            if (map.Length + block.Length <= budgetChars)
            {
                map.Append(block);
                first ??= (file.Path, Outlines.Leaf(file.Definitions).Qualified);
            }
        }

        return first is not { } example ? "" : "\n\n# Related code map (signatures and line ranges)\n\nWhat the lines above use from other files, the most "
            + $"telling first. Read one whole with its doc comment by its symbol: {Outlines.ReadCall(example.Path, "symbol", example.Symbol)}.\n" + map;
    }

    [GeneratedRegex(@"(?<![\w/.-])(?<path>(?:[\w.-]+/)*[\w-][\w.-]*\.[A-Za-z][A-Za-z0-9]{0,7})(?::(?<start>\d+)(?:-(?<end>\d+))?)?")]
    private static partial Regex Named();

    // A path the brief names that the tools may not read (a hidden folder, outside the workspace) is no file to preload,
    // and no file of the same name elsewhere stands in for it.
    private static (string? Path, bool Refused) Existing(ToolContext tools, string named)
    {
        try
        {
            return (tools.Files.FileExists(named) ? tools.Files.Normalize(named) : null, false);
        }
        catch (ToolInputException)
        {
            return (null, true);
        }
    }

    private static int? Number(Group group) =>
        group.Success && int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
}
