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

        var explained = SectionOf(report);
        var files = UnifiedDiffReader.Read(work.Diff());
        var touched = new List<string>();
        foreach (var item in Items.Where(i => !Names(explained, i)))
        {
            // A name the code defines (now or at the base) is checked as code, whatever it looks like; anything else as a path.
            if (IsDefinition(item))
            {
                touched.AddRange(DefinitionsTouched(item, files));
                continue;
            }

            var glob = Glob(item);
            touched.AddRange(files.Where(f => glob.IsMatch(f.Path) || (f.OldPath is { } old && glob.IsMatch(old)) || FileName(f.Path) == item)
                .Select(f => $"`{item}`: you change {f.Path}"));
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

    // Lines the work adds or removes inside a definition of the name, and a definition the base has that the work no
    // longer has (a deleted file, a renamed member): either changes what the brief keeps.
    private IEnumerable<string> DefinitionsTouched(string item, IReadOnlyList<FileDiff> files)
    {
        // Each definition the base has, by file and full name, that the work has fewer of: one of two namesakes counts too.
        var now = code.Find(item).GroupBy(a => (a.File.Path, a.Definition.Qualified)).ToDictionary(g => g.Key, g => g.Count());
        foreach (var same in code.FindAtBase(item).GroupBy(a => (a.File.Path, a.Definition.Qualified)))
        {
            foreach (var gone in same.Skip(now.GetValueOrDefault(same.Key)))
            {
                yield return $"`{item}`: you remove or rename its definition at {gone.File.Path}:{gone.Definition.Line}";
            }
        }

        foreach (var file in files)
        {
            if (file.Deleted)
            {
                continue;
            }

            // A removed line belongs to the block of the line it followed (the first line of the file when none).
            var changed = new List<int>();
            var next = 1;
            foreach (var line in file.Lines)
            {
                if (line.Kind == '-')
                {
                    changed.Add(Math.Max(1, next - 1));
                    continue;
                }

                if (line.Kind == '+')
                {
                    changed.Add(line.NewLine);
                }

                next = line.NewLine + 1;
            }

            foreach (var definition in code.File(file.Path)?.Definitions ?? [])
            {
                // The name whole: `total` is not `subtotal`, `Order.total` is not `MyOrder.total`.
                if ((definition.Name == item || definition.Qualified == item || definition.Qualified.EndsWith("." + item, StringComparison.Ordinal)
                        || definition.Qualified.EndsWith("::" + item, StringComparison.Ordinal))
                    && changed.Any(n => definition.Line <= n && n <= definition.EndLine))
                {
                    yield return $"`{item}`: you change {definition.Qualified} at {file.Path}:{definition.Line}";
                }
            }
        }
    }

    // A name shaped like code (Order.total, game::Player, Legacy) that the code defines now or defined at the base. A
    // file name (README.md, Makefile) is one only when it is also a definition, which it is not.
    private bool IsDefinition(string item) =>
        !item.Contains('/', StringComparison.Ordinal) && !item.Contains('*', StringComparison.Ordinal) && CodeName().IsMatch(item)
        && (code.Find(item).Count > 0 || code.FindAtBase(item).Count > 0);

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    // The section starts at a line of its own ("UNTOUCHED:" is another field) and runs to the next field or the end.
    private static string SectionOf(string report)
    {
        if (SectionStart().Match(report) is not { Success: true } start)
        {
            return "";
        }

        var rest = report[(start.Index + start.Length)..];
        return NextField().Match(rest) is { Success: true } next ? rest[..next.Index] : rest;
    }

    // The item as a name of its own: `Order.total` is not explained by "Order.totals" or "MyOrder.total".
    private static bool Names(string section, string item) =>
        Regex.IsMatch(section, $@"(?<![\w./-]){Regex.Escape(item)}(?![\w/-]|\.\w)", RegexOptions.CultureInvariant);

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

    [GeneratedRegex(@"\A[A-Za-z_]\w*(?:(?:\.|::)[A-Za-z_]\w*)*\z")]
    private static partial Regex CodeName();

    [GeneratedRegex(@"^[ \t]*TOUCHED:", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex SectionStart();

    [GeneratedRegex(@"^[A-Z][A-Z ]{2,}:", RegexOptions.Multiline)]
    private static partial Regex NextField();
}
