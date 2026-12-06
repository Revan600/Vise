using System.Text.RegularExpressions;
using Vise.CodeIntel;
using Vise.CodeIntel.Engine;

namespace Vise.Review;

/// <summary>The items a review must answer, and notes on what did not fit (not numbered, nothing to answer).</summary>
public sealed record Pack(IReadOnlyList<string> Items, IReadOnlyList<string> Notes)
{
    public static Pack Empty { get; } = new([], []);
}

/// <summary>
/// Places a review must look at, found mechanically from the diff and the code index: what weaker reviewers miss is what
/// they never open - the condition the work dropped, the twin call site, the caller it did not touch, the test
/// expectation it rewrote. Each item is a place to look, never a finding by itself; each kind has a quota, and what does
/// not fit is said in a note.
/// </summary>
public sealed partial class FactPack(CodeIndex code, IReadOnlyList<Regex> testFiles, Regex assertion)
{
    public const int MaxConditions = 12;
    public const int MaxTwins = 5;
    public const int MaxCallers = 10;
    public const int MaxExpectations = 10;
    public const int MaxChars = 16_000;
    private const int MaxCallerUses = 15;
    private const int MinTwinUses = 2;
    private const int MaxTwinUses = 6;
    private const int MaxDeclarations = 2;
    private const int Found = 50;
    private const int MaxQuote = 170;

    // Names every type has or every action implements: their uses say nothing about this change.
    private static readonly HashSet<string> CommonMembers = new(StringComparer.Ordinal)
    {
        "Start", "Tick", "Stop", "Dispose", "ToString", "Equals", "GetHashCode", "Create", "Read", "Write", "Update", "Reset", "Clear",
        "Add", "Remove", "Contains", "Get", "Set", "Run", "Execute", "Build", "Load", "Save", "Parse", "TryParse", "Format", "Invoke",
        "Name", "Id", "Count", "Value", "Key", "Length", "Current", "Instance", "Empty", "Default",
        "__init__", "__str__", "__repr__", "get", "set", "add", "remove", "run", "main", "len", "str", "int", "print",
    };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "else", "elif", "elsif", "while", "when", "unless", "guard", "is", "not", "and", "or", "null", "nil", "None", "true", "false",
        "True", "False", "var", "let", "const", "return", "new", "out", "ref", "in", "this", "self", "await", "case", "switch", "default",
    };

    public Pack Build(IReadOnlyList<FileDiff> diff)
    {
        var added = diff.SelectMany(f => f.Lines.Where(l => l.Kind == '+').Select(l => (f.Path, l.NewLine))).ToHashSet();
        string Mark(string path, int line) => added.Contains((path, line)) ? "[changed by the work]" : "[not touched]";
        var notes = new List<string>();
        var items = new List<string>();

        var conditions = diff.Where(f => !IsTest(f.Path)).SelectMany(DroppedConditions).ToList();
        items.AddRange(conditions.Take(MaxConditions));
        if (conditions.Count > MaxConditions)
        {
            notes.Add($"{conditions.Count - MaxConditions} more removed or thinned conditions are in the diff: read every removed condition.");
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        items.AddRange(Twins(diff, Mark, listed, notes));
        items.AddRange(Callers(diff, Mark, listed, notes));

        var expectations = diff.Where(f => IsTest(f.Path)).SelectMany(ChangedExpectations).ToList();
        items.AddRange(expectations.Take(MaxExpectations));
        if (expectations.Count > MaxExpectations)
        {
            notes.Add($"{expectations.Count - MaxExpectations} more changed test expectations are in the diff.");
        }

        var all = items.Distinct(StringComparer.Ordinal).ToList();
        var kept = new List<string>();
        var size = 0;
        foreach (var item in all)
        {
            if (size + item.Length > MaxChars)
            {
                notes.Add($"{all.Count - kept.Count} more items did not fit here.");
                break;
            }

            kept.Add(item);
            size += item.Length;
        }

        return new Pack(kept, notes);
    }

    private bool IsTest(string path) => testFiles.Any(g => g.IsMatch(path));

    // A removed condition whose terms the work no longer tests: a renamed or reworded one that keeps its terms and its
    // operators is no item.
    private static IEnumerable<string> DroppedConditions(FileDiff file)
    {
        var addedLines = file.Lines.Where(l => l.Kind == '+').ToList();
        var addedText = addedLines.Select(l => Squeeze(l.Text)).ToHashSet(StringComparer.Ordinal);
        var addedTerms = Identifiers(string.Join('\n', addedLines.Select(l => l.Text)));
        foreach (var line in file.Lines.Where(l => l.Kind == '-' && IsCondition(l.Text) && !addedText.Contains(Squeeze(l.Text))))
        {
            var terms = Identifiers(line.Text);
            if (terms.Count == 0)
            {
                continue;
            }

            var lost = terms.Where(t => !addedTerms.Contains(t)).ToList();
            var best = addedLines.Select(a => (Line: a, Shared: Identifiers(a.Text).Count(terms.Contains))).OrderByDescending(x => x.Shared).FirstOrDefault();
            var similar = best.Line.Text is not null && best.Shared * 2 >= terms.Count;
            var negationGone = Negated().Matches(line.Text).Any(m => lost.Contains(m.Groups[1].Value) || lost.Contains(m.Groups[2].Value));
            // The same terms compared another way (> for >=) is the edge case moved: that is an item too.
            var before = Comparisons(line.Text);
            var after = similar ? Comparisons(best.Line.Text!) : "";
            var comparisonChanged = similar && before != after;
            if ((lost.Count == 0 && !comparisonChanged) || (similar && !comparisonChanged && Operators(best.Line.Text!) >= Operators(line.Text) && !negationGone))
            {
                continue;
            }

            var now = similar ? $"now {file.Path}:{best.Line.NewLine}: `{Squeeze(best.Line.Text!)}`" : "nothing like it is left in this hunk";
            var what = comparisonChanged ? $"The comparison changed: {before} -> {after}." : $"Gone from the condition: {string.Join(", ", lost.Take(6))}.";
            yield return $"A condition the work removed or changed. {file.Path}:{line.OldLine} on the base: `{Squeeze(line.Text)}` - {now}. "
                + $"{what} Which case did it serve (why), and what happens to that case now?";
        }
    }

    // A call the work adds, and the other places that make the same call: one may carry a condition the other lacks.
    private IEnumerable<string> Twins(IReadOnlyList<FileDiff> diff, Func<string, int, string> mark, HashSet<string> listed, List<string> notes)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in diff)
        {
            var removed = string.Join('\n', file.Lines.Where(l => l.Kind == '-').Select(l => l.Text));
            foreach (var line in file.Lines.Where(l => l.Kind == '+'))
            {
                foreach (Match call in MemberCall().Matches(line.Text))
                {
                    var name = call.Groups[1].Value;
                    if (!CommonMembers.Contains(name) && !Regex.IsMatch(removed, $@"\b{Regex.Escape(name)}\s*\("))
                    {
                        names.Add(name);
                    }
                }
            }
        }

        var count = 0;
        foreach (var name in names)
        {
            if (count >= MaxTwins)
            {
                notes.Add("More calls were added than are listed here: refs shows each one's other call sites.");
                yield break;
            }

            // A name defined once or twice, called at a handful of places: there a twin means something.
            if (code.Find(name).Count is 0 or > MaxDeclarations)
            {
                continue;
            }

            var calls = code.References(name, "", Found).Where(r => r.Arguments is not null).ToList();
            var changedHere = calls.Count(c => mark(c.Path, c.Line).StartsWith("[changed", StringComparison.Ordinal));
            if (calls.Count is < MinTwinUses or > MaxTwinUses || changedHere == 0)
            {
                continue;
            }

            listed.Add(name);
            count++;
            yield return $"A call the work adds or changes, and its twins. `{name}(` is called at {calls.Count} places; {changedHere} changed here, "
                + $"{calls.Count - changedHere} not:\n" + string.Join('\n', calls.Select(c => $"    {mark(c.Path, c.Line)} {c.Path}:{c.Line}: {Squeeze(c.Text)}"))
                + "\n    Does every call apply the same condition, or does one do it the old way, or unconditionally?";
        }
    }

    // The definitions the work changes (lines added, or only removed) and their uses the work did not touch.
    private IEnumerable<string> Callers(IReadOnlyList<FileDiff> diff, Func<string, int, string> mark, HashSet<string> listed, List<string> notes)
    {
        var count = 0;
        foreach (var (path, definition) in Changed(diff))
        {
            if (listed.Contains(definition.Name) || CommonMembers.Contains(definition.Name))
            {
                continue;
            }

            // By name the index finds every member so called: with others about, only uses of this one (qualified, in scope, by type) count.
            var several = code.Find(definition.Name).Count > 1;
            var uses = code.References(definition.Qualified, "", Found)
                .Where(r => !(r.Path == path && definition.Line <= r.Line && r.Line <= definition.EndLine))
                .Where(r => definition.MinArguments < 0 || r.Arguments is not null)
                .Where(r => !several || r.Exact || r.Path == path)
                .ToList();
            var untouched = uses.Count(u => mark(u.Path, u.Line).StartsWith("[not", StringComparison.Ordinal));
            if (untouched == 0)
            {
                continue;
            }

            if (uses.Count > MaxCallerUses)
            {
                notes.Add($"`{definition.Qualified}` ({path}:{definition.Line}) changed and has {uses.Count} uses: too many to list, refs shows them.");
                continue;
            }

            if (count >= MaxCallers)
            {
                notes.Add("More changed definitions have uses than are listed here: refs on each changed definition.");
                yield break;
            }

            listed.Add(definition.Name);
            count++;
            yield return $"Who uses what changed. `{definition.Qualified}` ({path}:{definition.Line}-{definition.EndLine}) was changed; its uses:\n"
                + string.Join('\n', uses.Select(u => $"    {mark(u.Path, u.Line)} {u.Path}:{u.Line}: {Squeeze(u.Text)}"))
                + "\n    Is each still right? Which pass the new value and which leave it out?";
        }
    }

    // The innermost definition around each changed line of the work; a removed line counts where the line before it is.
    private IEnumerable<(string Path, Definition Definition)> Changed(IReadOnlyList<FileDiff> diff)
    {
        var seen = new HashSet<(string, int)>();
        foreach (var file in diff.Where(f => !f.Deleted && !IsTest(f.Path)))
        {
            if (code.File(file.Path) is not { } indexed)
            {
                continue;
            }

            foreach (var line in ChangedLines(file).Distinct())
            {
                if (indexed.Definitions.Where(d => d.Line <= line && line <= d.EndLine).MaxBy(d => d.Line) is { } definition
                    && seen.Add((file.Path, definition.Line)))
                {
                    yield return (file.Path, definition);
                }
            }
        }
    }

    // An existing test expectation the work changed, with the test it sits in.
    private IEnumerable<string> ChangedExpectations(FileDiff file)
    {
        var addedText = file.Lines.Where(l => l.Kind == '+').Select(l => Squeeze(l.Text)).ToHashSet(StringComparer.Ordinal);
        var next = 1;
        foreach (var line in file.Lines)
        {
            if (line.Kind != '-')
            {
                next = line.NewLine + 1;
                continue;
            }

            if (!assertion.IsMatch(line.Text) || addedText.Contains(Squeeze(line.Text)))
            {
                continue;
            }

            var at = Math.Max(1, next - 1);
            var test = code.File(file.Path)?.Definitions.Where(d => d.Line <= at && at <= d.EndLine).MaxBy(d => d.Line)?.Qualified;
            yield return $"An existing test expectation the work changed. {file.Path}:{line.OldLine} on the base: `{Squeeze(line.Text)}`"
                + (test is null ? "" : $" in {test}") + ". What did the old value say the system does in that test's scenario (why on its line "
                + "says which case it holds), what does it do now, and does the task decide the new behaviour?";
        }
    }

    // Lines of the work a hunk changes: an added line where it is, a removed one where the line before it is.
    private static IEnumerable<int> ChangedLines(FileDiff file)
    {
        var next = 1;
        foreach (var line in file.Lines)
        {
            if (line.Kind == '-')
            {
                yield return Math.Max(1, next - 1);
                continue;
            }

            if (line.Kind == '+')
            {
                yield return line.NewLine;
            }

            next = line.NewLine + 1;
        }
    }

    // A line that tests something: a condition keyword, && or ||, and/or, not a comment; a nullable type (string?) is no condition.
    private static bool IsCondition(string line) => !Comment().IsMatch(line) && ConditionShape().IsMatch(line);

    private static int Operators(string line) => LogicalOperator().Count(line);

    private static string Comparisons(string line) => string.Join(' ', Comparison().Matches(line).Select(m => m.Value));

    private static HashSet<string> Identifiers(string text) =>
        [.. Identifier().Matches(text).Select(m => m.Value).Where(w => !Keywords.Contains(w))];

    private static string Squeeze(string text)
    {
        var squeezed = Whitespace().Replace(text.Trim(), " ");
        return squeezed.Length <= MaxQuote ? squeezed : squeezed[..MaxQuote] + "...";
    }

    [GeneratedRegex(@"\b(if|while|when|elif|elsif|unless|guard)\b|&&|\|\||\s(and|or)\s")]
    private static partial Regex ConditionShape();

    [GeneratedRegex(@"^\s*(//|#|\*|/\*|--)")]
    private static partial Regex Comment();

    [GeneratedRegex(@"&&|\|\||\s(and|or)\s")]
    private static partial Regex LogicalOperator();

    // Comparison operators with something on both sides, not arrows (=>, ->) or generics.
    [GeneratedRegex(@"(?<=\s)(<=|>=|==|!=|<|>)(?=\s)")]
    private static partial Regex Comparison();

    [GeneratedRegex(@"!\s*([A-Za-z_]\w*)|\bnot\s+([A-Za-z_]\w*)")]
    private static partial Regex Negated();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\.\s*([A-Za-z_]\w*)\s*\(")]
    private static partial Regex MemberCall();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
