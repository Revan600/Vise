using System.Text.RegularExpressions;
using Vise.CodeIntel;

namespace Vise.Review;

/// <summary>
/// Places a review must look at, found mechanically from the diff and the code index: what weaker reviewers miss is what
/// they never open - the condition the work dropped, the caller it did not touch, the twin call site, the test
/// expectation it rewrote. Each item is a place to look, never a finding by itself.
/// </summary>
public sealed partial class FactPack(CodeIndex code, IReadOnlyList<Regex> testFiles, Regex assertion)
{
    public const int MaxItems = 20;
    private const int MaxDefinitionsPerFile = 6;
    private const int MaxUses = 4;
    private const int MaxTwinUses = 10;

    public IReadOnlyList<string> Build(IReadOnlyList<FileDiff> diff)
    {
        var items = new List<string>();
        var changed = diff.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var file in diff)
        {
            if (testFiles.Any(g => g.IsMatch(file.Path)))
            {
                items.AddRange(ChangedExpectations(file));
            }
            else
            {
                items.AddRange(DroppedConditions(file));
            }
        }

        foreach (var file in diff.Where(f => !f.Deleted))
        {
            items.AddRange(UntouchedCallers(file, changed));
        }

        items.AddRange(Twins(diff, changed));
        return [.. items.Distinct(StringComparer.Ordinal).Take(MaxItems)];
    }

    // A removed line with a condition and no identical line added back: the case it guarded may be lost.
    private static IEnumerable<string> DroppedConditions(FileDiff file)
    {
        var added = file.Lines.Where(l => l.Kind == '+').Select(l => l.Text.Trim()).ToHashSet(StringComparer.Ordinal);
        foreach (var line in file.Lines.Where(l => l.Kind == '-' && Condition().IsMatch(l.Text) && !added.Contains(l.Text.Trim())))
        {
            yield return $"{file.Path}:{line.OldLine} on the base: the work removes or rewrites the condition `{Short(line.Text)}`. "
                + "Which case was it written for (why), and is that case still handled?";
        }
    }

    private IEnumerable<string> ChangedExpectations(FileDiff file)
    {
        var added = file.Lines.Where(l => l.Kind == '+').Select(l => l.Text.Trim()).ToHashSet(StringComparer.Ordinal);
        foreach (var line in file.Lines.Where(l => l.Kind == '-' && assertion.IsMatch(l.Text) && !added.Contains(l.Text.Trim())))
        {
            yield return $"{file.Path}:{line.OldLine} on the base: an existing test expectation changes: `{Short(line.Text)}`. "
                + "What case does it hold (why), and is the new expectation right?";
        }
    }

    // Definitions the work changes, with uses in files the work does not touch.
    private IEnumerable<string> UntouchedCallers(FileDiff file, HashSet<string> changed)
    {
        var touched = file.Lines.Where(l => l.Kind == '+').Select(l => l.NewLine).ToList();
        if (touched.Count == 0 || code.File(file.Path) is not { } indexed)
        {
            yield break;
        }

        var definitions = indexed.Definitions
            .Where(d => d.MinArguments >= 0 && touched.Any(n => d.Line <= n && n <= d.EndLine))
            .Take(MaxDefinitionsPerFile);
        foreach (var definition in definitions)
        {
            var uses = code.References(definition.Qualified, "", 50)
                .Where(r => !changed.Contains(r.Path) && (r.Exact || code.Find(definition.Name).Count == 1))
                .ToList();
            if (uses.Count == 0)
            {
                continue;
            }

            var shown = string.Join(", ", uses.Take(MaxUses).Select(u => $"{u.Path}:{u.Line}"));
            yield return $"{definition.Qualified} changes ({file.Path}:{definition.Line}); it is used at {shown}"
                + (uses.Count > MaxUses ? $" and {uses.Count - MaxUses} more" : "") + ", which the work does not touch. Does each still get what it expects?";
        }
    }

    // A call the work adds to a name that other untouched places call too: they may need the same rule.
    private IEnumerable<string> Twins(IReadOnlyList<FileDiff> diff, HashSet<string> changed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in diff)
        {
            foreach (var line in file.Lines.Where(l => l.Kind == '+'))
            {
                foreach (Match call in Call().Matches(line.Text))
                {
                    var name = call.Groups[1].Value;
                    if (!seen.Add(name) || code.Find(name).Count == 0)
                    {
                        continue;
                    }

                    var others = code.References(name, "", MaxTwinUses + 1).Where(r => !changed.Contains(r.Path) && r.Arguments is not null).ToList();
                    if (others.Count is > 0 and <= MaxTwinUses)
                    {
                        yield return $"{file.Path}:{line.NewLine}: the work adds a call to {name}; it is also called at "
                            + string.Join(", ", others.Take(MaxUses).Select(o => $"{o.Path}:{o.Line}")) + ". Do those apply the same rule?";
                    }
                }
            }
        }
    }

    private static string Short(string text) => text.Trim() is var t && t.Length <= 120 ? t : t[..120] + "...";

    [GeneratedRegex(@"\b(if|while|when|unless|elif|elsif|case|guard|where)\b|&&|\|\||\?\s*[^.:\s]")]
    private static partial Regex Condition();

    [GeneratedRegex(@"\b([A-Za-z_][A-Za-z0-9_]*)\s*\(")]
    private static partial Regex Call();
}
