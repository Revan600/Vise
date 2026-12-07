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
/// they never open - the condition the work dropped or turned, the twin call site, the caller it did not touch, the test
/// expectation it rewrote. Each item is a place to look, never a finding by itself; each kind has a quota, and what does
/// not fit is said in a note.
/// </summary>
/// <param name="origin">Where a line of the base came from (a commit's id, date and subject), or null when unknown.</param>
public sealed partial class FactPack(CodeIndex code, IReadOnlyList<Regex> testFiles, Regex assertion, Func<string, int, CancellationToken, Task<string?>>? origin = null)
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

    // How far from a removed line an added line may be and still be its rewrite: about one hunk.
    private const int Nearby = 12;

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

    public async Task<Pack> BuildAsync(IReadOnlyList<FileDiff> diff, CancellationToken cancellationToken = default)
    {
        var added = diff.SelectMany(f => f.Lines.Where(l => l.Kind == '+').Select(l => (f.Path, l.NewLine))).ToHashSet();
        string Mark(string path, int line) => added.Contains((path, line)) ? "[changed by the work]" : "[not touched]";
        var notes = new List<string>();
        var items = new List<string>();

        var conditions = diff.Where(f => !IsTest(f.Path)).SelectMany(DroppedConditions).ToList();
        items.AddRange(conditions.Take(MaxConditions));
        if (conditions.Count > MaxConditions)
        {
            notes.Add($"{conditions.Count - MaxConditions} more removed or changed conditions are in the diff: read every removed condition.");
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        var twinCandidates = TwinCandidates(diff);
        var callerCandidates = Changed(diff).Where(c => !CommonMembers.Contains(c.Definition.Name)).ToList();
        var queries = new List<ReferenceQuery>(twinCandidates.Count + callerCandidates.Count);
        foreach (var (name, language) in twinCandidates)
        {
            queries.Add(new ReferenceQuery(name, Found, Language: language));
        }

        foreach (var (path, definition) in callerCandidates)
        {
            queries.Add(new ReferenceQuery(definition.Qualified, Found, Language: code.LanguageName(path)));
        }

        var references = code.ReferencesMany(queries, "", cancellationToken);
        items.AddRange(Twins(twinCandidates, references, Mark, listed, notes));
        items.AddRange(Callers(callerCandidates, references, twinCandidates.Count, Mark, listed, notes));

        var expectations = new List<string>();
        foreach (var file in diff.Where(f => IsTest(f.Path)))
        {
            foreach (var (line, text) in ChangedExpectations(file))
            {
                if (expectations.Count >= MaxExpectations)
                {
                    expectations.Add(text);
                    continue;
                }

                var came = origin is null ? null : await origin(file.Path, line, cancellationToken);
                expectations.Add(text + (came is null ? "" : $" The old line came with: {came}."));
            }
        }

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

    // A removed condition the work no longer tests the same way: terms gone, a comparison moved (> for >=), a negation
    // dropped or added, && turned into || - against the added lines around it. A rewording that keeps all of those is no item.
    private static IEnumerable<string> DroppedConditions(FileDiff file)
    {
        var addedText = file.Lines.Where(l => l.Kind == '+').Select(l => Squeeze(l.Text)).ToHashSet(StringComparer.Ordinal);
        foreach (var (line, at) in RemovedWithPlace(file))
        {
            if (!IsCondition(line.Text) || addedText.Contains(Squeeze(line.Text)))
            {
                continue;
            }

            var terms = Identifiers(line.Text);
            if (terms.Count == 0)
            {
                continue;
            }

            var around = file.Lines.Where(l => l.Kind == '+' && Math.Abs(l.NewLine - at) <= Nearby).ToList();
            var aroundTerms = Identifiers(string.Join('\n', around.Select(l => l.Text)));
            var lost = terms.Where(t => !aroundTerms.Contains(t)).ToList();
            var best = around.Select(a => (Line: a, Shared: Identifiers(a.Text).Count(terms.Contains))).OrderByDescending(x => x.Shared).FirstOrDefault();
            var similar = best.Line.Text is not null && best.Shared * 2 >= terms.Count;
            var changes = new List<string>();
            if (lost.Count > 0)
            {
                changes.Add($"Gone from the condition: {string.Join(", ", lost.Take(6))}.");
            }

            if (similar)
            {
                var now = best.Line.Text!;
                if (Comparisons(line.Text) is var before && Comparisons(now) is var after && before != after)
                {
                    changes.Add($"The comparison changed: {Shown(before)} -> {Shown(after)}.");
                }

                if (Logic(line.Text) is var was && Logic(now) is var becomes && was != becomes)
                {
                    changes.Add($"The logic changed: {Shown(was)} -> {Shown(becomes)}.");
                }

                var negatedBefore = Negations(line.Text);
                var negatedAfter = Negations(now);
                if (!negatedBefore.SetEquals(negatedAfter) && negatedBefore.Union(negatedAfter).Any(terms.Contains))
                {
                    changes.Add($"The negation changed: not {Shown(string.Join(", ", negatedBefore.Order(StringComparer.Ordinal)))} -> "
                        + $"not {Shown(string.Join(", ", negatedAfter.Order(StringComparer.Ordinal)))}.");
                }
            }

            if (changes.Count == 0)
            {
                continue;
            }

            var where = similar ? $"now {file.Path}:{best.Line.NewLine}: `{Squeeze(best.Line.Text!)}`" : "nothing like it is left around it";
            yield return $"A condition the work removed or changed. {file.Path}:{line.OldLine} on the base: `{Squeeze(line.Text)}` - {where}. "
                + $"{string.Join(' ', changes)} Which case did it serve (why), and what happens to that case now?";
        }
    }

    // A call the work adds, and the other places that make the same call: one may carry a condition the other lacks.
    private List<(string Name, string? Language)> TwinCandidates(IReadOnlyList<FileDiff> diff)
    {
        var byName = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var file in diff.Where(f => !IsTest(f.Path)))
        {
            var fileLanguage = code.LanguageName(file.Path);
            var removed = string.Join('\n', file.Lines.Where(l => l.Kind == '-').Select(l => l.Text));
            foreach (var line in file.Lines.Where(l => l.Kind == '+'))
            {
                foreach (Match call in MemberCall().Matches(line.Text))
                {
                    var name = call.Groups[1].Value;
                    if (!CommonMembers.Contains(name) && !Regex.IsMatch(removed, $@"\b{Regex.Escape(name)}\s*\("))
                    {
                        if (!byName.TryGetValue(name, out var languages))
                        {
                            byName[name] = languages = new HashSet<string>(StringComparer.Ordinal);
                        }

                        if (fileLanguage is not null)
                        {
                            languages.Add(fileLanguage);
                        }
                    }
                }
            }
        }

        var candidates = new List<(string Name, string? Language)>();
        foreach (var (name, languages) in byName)
        {
            // A name defined once or twice, called at a handful of places outside the tests: there a twin means something.
            if (code.Find(name).Count is 0 or > MaxDeclarations)
            {
                continue;
            }

            candidates.Add((name, languages.Count == 1 ? languages.First() : null));
        }

        return candidates;
    }

    private IEnumerable<string> Twins(
        List<(string Name, string? Language)> candidates, IReadOnlyList<IReadOnlyList<Reference>> references,
        Func<string, int, string> mark, HashSet<string> listed, List<string> notes)
    {
        var count = 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (count >= MaxTwins)
            {
                notes.Add("More calls were added than are listed here: grep on each one's name shows its other call sites.");
                yield break;
            }

            var name = candidates[i].Name;
            var calls = references[i].Where(r => r.Arguments is not null && !IsTest(r.Path)).ToList();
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
    private IEnumerable<string> Callers(
        List<(string Path, Definition Definition)> candidates, IReadOnlyList<IReadOnlyList<Reference>> references, int offset,
        Func<string, int, string> mark, HashSet<string> listed, List<string> notes)
    {
        var count = 0;
        for (var i = 0; i < candidates.Count; i++)
        {
            var (path, definition) = candidates[i];
            if (listed.Contains(definition.Name))
            {
                continue;
            }

            // By name the index finds every member so called: with others about, only uses of this one (qualified, in scope, by type) count.
            var several = code.Find(definition.Name).Count > 1;
            var uses = references[offset + i]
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
                notes.Add($"`{definition.Qualified}` ({path}:{definition.Line}) changed and has {uses.Count} uses: too many to list, grep on its name shows them.");
                continue;
            }

            if (count >= MaxCallers)
            {
                notes.Add("More changed definitions have uses than are listed here: grep on each changed definition's name.");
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

            var lines = file.Lines.Where(l => l.Kind == '+').Select(l => l.NewLine).Concat(RemovedWithPlace(file).Select(r => r.At));
            foreach (var line in lines.Distinct())
            {
                if (indexed.Definitions.Where(d => d.Line <= line && line <= d.EndLine).MaxBy(d => d.Line) is { } definition
                    && seen.Add((file.Path, definition.Line)))
                {
                    yield return (file.Path, definition);
                }
            }
        }
    }

    // Each existing test expectation the work changed, with its line on the base and the test it sits in.
    private IEnumerable<(int Line, string Text)> ChangedExpectations(FileDiff file)
    {
        var addedText = file.Lines.Where(l => l.Kind == '+').Select(l => Squeeze(l.Text)).ToHashSet(StringComparer.Ordinal);
        foreach (var (line, at) in RemovedWithPlace(file))
        {
            if (!assertion.IsMatch(line.Text) || addedText.Contains(Squeeze(line.Text)))
            {
                continue;
            }

            var test = code.File(file.Path)?.Definitions.Where(d => d.Line <= at && at <= d.EndLine).MaxBy(d => d.Line)?.Qualified;
            yield return (line.OldLine, $"An existing test expectation the work changed. {file.Path}:{line.OldLine} on the base: `{Squeeze(line.Text)}`"
                + (test is null ? "" : $" in {test}") + ". What did the old value say the system does in that test's scenario, what does it do now, "
                + "and does the task decide the new behaviour?");
        }
    }

    // Each removed line with where it sits in the work: the line before it there (the first line when none).
    private static IEnumerable<(DiffLine Line, int At)> RemovedWithPlace(FileDiff file)
    {
        var next = 1;
        foreach (var line in file.Lines)
        {
            if (line.Kind == '-')
            {
                yield return (line, Math.Max(1, next - 1));
                continue;
            }

            next = line.NewLine + 1;
        }
    }

    // A line that tests something: a condition keyword, && or ||, and/or, not a comment; a nullable type (string?) is no condition.
    private static bool IsCondition(string line) => !Comment().IsMatch(line) && ConditionShape().IsMatch(line);

    private static string Comparisons(string line) => string.Join(' ', Comparison().Matches(line).Select(m => m.Value));

    private static string Logic(string line) => string.Join(' ', LogicalOperator().Matches(line).Select(m => m.Value.Trim()));

    private static HashSet<string> Negations(string line) =>
        [.. Negated().Matches(line).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)];

    private static string Shown(string operators) => operators.Length == 0 ? "(none)" : operators;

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

    // Comparison operators, spaced or not, but not arrows (=>, ->), shifts (<<, >>) or compound assignments.
    [GeneratedRegex(@"(?<![<>=!\-+*/&|^%])(===|!==|<=|>=|==|!=|<|>)(?![<>=])")]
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
