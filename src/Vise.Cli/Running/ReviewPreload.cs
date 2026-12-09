using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.CodeIntel;
using Vise.Config.Project;
using Vise.Review;
using Vise.Tools.Files;

namespace Vise.Cli.Running;

/// <summary>
/// Code preloaded for round 2+ follow-up delta reviews: enclosing definitions around each hunk changed since the prior round
/// and any new untouched caller/twin sites cited by the delta fact pack. Reads strictly through the reviewer's hidden-filtered
/// workspace so briefs never leak.
/// </summary>
internal static partial class ReviewPreload
{
    public const int MaxTargets = 16;
    private const int ContextAround = 15;
    private const int MergeGap = 10;
    private const int MaxRangeLines = 150;
    private const int MaxPackDefLines = 80;

    public static async Task<ReviewPreloadResult> BuildAsync(
        IReadOnlyList<FileDiff> files, IReadOnlyList<string> packItems, IReadOnlyList<Regex> testFiles, ToolContext seen, ProjectConfig config,
        int budgetChars, CancellationToken cancellationToken)
    {
        if (budgetChars <= 0 || (files.Count == 0 && packItems.Count == 0))
        {
            return ReviewPreloadResult.Empty;
        }

        bool IsTest(string path) => testFiles.Any(g => g.IsMatch(path));
        var targets = new List<(string Path, int Start, int End)>();
        var covered = new Dictionary<string, List<(int Start, int End)>>(StringComparer.Ordinal);

        void AddMerged(string path, IEnumerable<(int Start, int End)> rawRanges)
        {
            if (seen.Files.Hidden(path) || !SafeExists(seen, path))
            {
                return;
            }

            var merged = MergeRanges(rawRanges);
            foreach (var (start, end) in merged)
            {
                if (targets.Count >= MaxTargets)
                {
                    return;
                }

                if (covered.TryGetValue(path, out var existing) && existing.Any(r => r.Start <= start && end <= r.End))
                {
                    continue;
                }

                targets.Add((path, start, end));
                if (!covered.TryGetValue(path, out existing))
                {
                    covered[path] = existing = [];
                }

                existing.Add((start, end));
            }
        }

        void AddFile(FileDiff file)
        {
            var spans = ChangedRanges(file, seen.Code);
            if (spans.Count > 0)
            {
                AddMerged(file.Path, spans);
            }
        }

        var readable = files.Where(f => !f.Deleted && !f.Binary).ToList();

        // Priority 1: modified non-test files (surrounding untouched code not shown in the diff).
        foreach (var file in readable.Where(f => !f.Added && !IsTest(f.Path)))
        {
            AddFile(file);
        }

        // Priority 2: untouched callers/twins named in the fact pack.
        var byPackFile = new Dictionary<string, List<(int Start, int End)>>(StringComparer.Ordinal);
        foreach (var item in packItems)
        {
            foreach (Match match in PackSite().Matches(item))
            {
                var path = match.Groups["path"].Value.Replace('\\', '/');
                if (!int.TryParse(match.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var line) || line < 1)
                {
                    continue;
                }

                if (!byPackFile.TryGetValue(path, out var list))
                {
                    byPackFile[path] = list = [];
                }

                var enclosing = seen.Code.File(path)?.Definitions
                    .Where(d => d.Line <= line && line <= d.EndLine && d.EndLine - d.Line + 1 <= MaxPackDefLines)
                    .MinBy(d => d.Line);
                list.Add(enclosing is not null
                    ? (enclosing.Line, enclosing.EndLine)
                    : (Math.Max(1, line - ContextAround), line + ContextAround));
            }
        }

        foreach (var (path, spans) in byPackFile)
        {
            AddMerged(path, spans);
        }

        // Priority 3: modified test files (context around changed expectations).
        foreach (var file in readable.Where(f => !f.Added && IsTest(f.Path)))
        {
            AddFile(file);
        }

        // Priority 4: newly added files (already inline in the diff; useful for line numbers if budget remains).
        foreach (var file in readable.Where(f => f.Added))
        {
            AddFile(file);
        }

        if (targets.Count == 0)
        {
            return ReviewPreloadResult.Empty;
        }

        var read = new ReadTool(seen.Files, seen.Text, seen.Code, config.Tools.Read);
        var text = new StringBuilder();
        var held = new List<string>();
        var left = new List<string>();
        var shown = new List<ShownLines>();
        var opened = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (path, start, end) in targets)
        {
            var clampedEnd = (int)Math.Min((long)end, start + MaxRangeLines - 1L);
            var input = new JsonObject { ["path"] = path, ["start_line"] = start, ["end_line"] = clampedEnd };
            var label = $"{path}:{start}-{clampedEnd}";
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
            foreach (var fileShown in outcome.Shown)
            {
                opened.Add(fileShown);
            }
        }

        if (held.Count == 0)
        {
            return ReviewPreloadResult.Empty;
        }

        var head = "# Read for you before your first step\n\n"
            + "The definitions around the delta's changes and any new fact pack lines, as read answers them "
            + "(with current line numbers). They are above you now: do not re-read these ranges."
            + (left.Count > 0 ? $" Left out, over the size budget: {string.Join(", ", left)}." : "");
        var full = head + text;
        var note = $"preloaded {held.Count} review target(s), {full.Length} chars: {string.Join(", ", held)}";
        return new ReviewPreloadResult(full, shown, [.. opened], note);
    }

    private static List<(int Start, int End)> ChangedRanges(FileDiff file, CodeIndex code)
    {
        var changedLines = new List<int>();
        var next = 1;
        foreach (var line in file.Lines)
        {
            if (line.Kind == '-')
            {
                changedLines.Add(Math.Max(1, next - 1));
                continue;
            }

            if (line.Kind == '+')
            {
                changedLines.Add(line.NewLine);
            }

            next = line.NewLine + 1;
        }

        if (changedLines.Count == 0)
        {
            return [];
        }

        var defs = code.File(file.Path)?.Definitions;
        var ranges = new List<(int Start, int End)>();
        foreach (var line in changedLines)
        {
            // Broadest enclosing definition that still fits in one read block (e.g. a whole method, not a 4000-line class).
            var enclosing = defs?.Where(d => d.Line <= line && line <= d.EndLine && d.EndLine - d.Line + 1 <= MaxRangeLines)
                .MinBy(d => d.Line);
            if (enclosing is not null)
            {
                ranges.Add((enclosing.Line, enclosing.EndLine));
            }
            else
            {
                ranges.Add((Math.Max(1, line - ContextAround), line + ContextAround));
            }
        }

        return ranges;
    }

    private static List<(int Start, int End)> MergeRanges(IEnumerable<(int Start, int End)> raw)
    {
        var sorted = raw.OrderBy(r => r.Start).ThenBy(r => r.End).ToList();
        if (sorted.Count == 0)
        {
            return [];
        }

        var merged = new List<(int Start, int End)>();
        var (curStart, curEnd) = sorted[0];
        for (var i = 1; i < sorted.Count; i++)
        {
            var (s, e) = sorted[i];
            var candidateEnd = Math.Max(curEnd, e);
            if (s <= curEnd + MergeGap && candidateEnd - curStart + 1 <= MaxRangeLines)
            {
                curEnd = candidateEnd;
            }
            else
            {
                merged.Add((curStart, curEnd));
                (curStart, curEnd) = (s, e);
            }
        }

        merged.Add((curStart, curEnd));
        return merged;
    }

    private static bool SafeExists(ToolContext seen, string path)
    {
        try
        {
            return seen.Files.FileExists(path);
        }
        catch (ToolInputException)
        {
            return false;
        }
    }

    // Matches "[not touched] path/to/file.ext:123:" lines produced by FactPack.
    [GeneratedRegex(@"\[not touched\]\s+(?<path>[^\s:]+):(?<line>\d+)")]
    private static partial Regex PackSite();
}
