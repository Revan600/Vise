using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Work;
using Vise.CodeIntel;

namespace Vise.Review;

/// <summary>
/// What the brief's "Do not touch" section names, checked without a model: a path or glob in backticks must not change,
/// a name in backticks must not have its definition changed. A change the report explains under <c>TOUCHED:</c>, naming
/// the item, passes.
/// </summary>
public sealed partial class DoNotTouchGate(string brief, IWorkChanges work, CodeIndex code) : IDoneGate
{
    public const string Section = "TOUCHED:";
    private const string AnyFolders = "\u0001";

    public string Name => "do-not-touch";

    /// <summary>The items of the brief's "Do not touch" section, in backticks.</summary>
    public IReadOnlyList<string> Items { get; } = Read(brief);

    public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
    {
        if (Items.Count == 0)
        {
            return Task.FromResult(GateVerdict.Pass("the brief names nothing not to touch"));
        }

        var explained = report.Contains(Section, StringComparison.OrdinalIgnoreCase) ? report[report.IndexOf(Section, StringComparison.OrdinalIgnoreCase)..] : "";
        var files = UnifiedDiffReader.Read(work.Diff());
        var touched = new List<string>();
        foreach (var item in Items.Where(i => !explained.Contains(i, StringComparison.Ordinal)))
        {
            if (LooksLikePath(item))
            {
                var glob = Glob(item);
                touched.AddRange(files.Where(f => glob.IsMatch(f.Path)).Select(f => $"`{item}`: you change {f.Path}"));
                continue;
            }

            foreach (var file in files.Where(f => !f.Deleted))
            {
                var lines = file.Lines.Where(l => l.Kind == '+').Select(l => l.NewLine).ToList();
                foreach (var definition in code.File(file.Path)?.Definitions ?? [])
                {
                    if ((definition.Name == item || definition.Qualified.EndsWith(item, StringComparison.Ordinal))
                        && lines.Any(n => definition.Line <= n && n <= definition.EndLine))
                    {
                        touched.Add($"`{item}`: you change {definition.Qualified} at {file.Path}:{definition.Line}");
                    }
                }
            }
        }

        if (touched.Count == 0)
        {
            return Task.FromResult(GateVerdict.Pass("nothing the brief says not to touch has changed"));
        }

        var text = new StringBuilder("The brief says not to touch these, and your work changes them:\n");
        foreach (var line in touched.Distinct(StringComparer.Ordinal))
        {
            text.Append("  ").Append(line).Append('\n');
        }

        text.Append($"Undo those changes (restore a file you need not change). If one cannot be avoided, keep it and explain it in your report under {Section}, ")
            .Append("naming the item and why the task needs it. Then report done again.");
        return Task.FromResult(GateVerdict.Refuse(text.ToString()));
    }

    private static List<string> Read(string brief)
    {
        var items = new List<string>();
        var inSection = false;
        var level = 0;
        foreach (var line in brief.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (Heading().Match(line) is { Success: true } heading)
            {
                if (inSection && heading.Groups[1].Length <= level)
                {
                    inSection = false;
                }

                if (heading.Groups[2].Value.Contains("do not touch", StringComparison.OrdinalIgnoreCase))
                {
                    inSection = true;
                    level = heading.Groups[1].Length;
                }

                continue;
            }

            if (inSection)
            {
                items.AddRange(Backticked().Matches(line).Select(m => m.Groups[1].Value.Trim()).Where(v => v.Length > 0));
            }
        }

        return [.. items.Distinct(StringComparer.Ordinal)];
    }

    private static bool LooksLikePath(string item) => item.Contains('/', StringComparison.Ordinal) || item.Contains('*', StringComparison.Ordinal)
        || Extension().IsMatch(item);

    // `src/market/` names a folder, `**/*.yaml` a glob, `a/b.cs` a file.
    private static Regex Glob(string item)
    {
        var pattern = item.EndsWith('/') ? item + "**" : item;
        var regex = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            regex.Append(pattern[i] switch
            {
                '*' when i + 1 < pattern.Length && pattern[i + 1] == '*' => AnyFolders,
                '*' => "[^/]*",
                '?' => "[^/]",
                var c => Regex.Escape(c.ToString()),
            });
            if (pattern[i] == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                i++;
            }
        }

        return new Regex(regex.Append('$').ToString().Replace(AnyFolders + "/", "(?:.*/)?", StringComparison.Ordinal).Replace(AnyFolders, ".*", StringComparison.Ordinal),
            RegexOptions.CultureInvariant);
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Backticked();

    [GeneratedRegex(@"\.[a-z0-9]{1,6}$")]
    private static partial Regex Extension();
}
