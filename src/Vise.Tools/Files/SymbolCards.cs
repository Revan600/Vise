using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Text;
using Vise.Workspace;

namespace Vise.Tools.Files;

/// <summary>Where a card looks for uses: under a file or folder, in the files a glob takes. Definitions are looked up everywhere.</summary>
/// <param name="Bodies">The most a card may take with the definitions' lines after it; 0 for a card without them.</param>
/// <param name="Arguments">Only uses that call with this many arguments.</param>
internal readonly record struct CardScope(string Under, string? Glob = null, int Bodies = 0, int? Arguments = null)
{
    private readonly Func<string, bool>? takes = Glob is null ? null : Files.Glob.Matcher(Glob);

    public bool Takes(string path) => takes is null || takes(path);

    /// <summary>The search was narrowed by a path or a glob.</summary>
    public bool Narrowed => Under.Length > 0 || Glob is not null;

    /// <summary>The path is under <see cref="Under"/> and the glob takes it.</summary>
    public bool Holds(string path) =>
        (Under.Length == 0 || path == Under || path.StartsWith(Under.TrimEnd('/') + "/", StringComparison.Ordinal)) && Takes(path);

    /// <summary>" (under src, in *.cs)" when the search was narrowed; empty otherwise.</summary>
    public string Text => Under.Length == 0 && Glob is null ? ""
        : $" ({(Under.Length > 0 ? $"under {Under}" : "")}{(Under.Length > 0 && Glob is not null ? ", " : "")}{(Glob is null ? "" : $"in {Glob}")})";
}

/// <summary>
/// grep for a bare name answers with where it is defined and used, each use with the member it stands in: models
/// search symbols with grep more than with any tool made for it, so grep gives the definitions and uses.
/// </summary>
internal sealed partial class SymbolCards(IWorkspaceFiles files, CodeIndex code, SourceText text, GrepOptions options)
{
    private const int MaxDefinitions = 10;
    private const int MaxCounted = 5_000;
    private const int MaxLineChars = 220;
    private const int MaxNamed = 8;
    private const int MaxBodiesPerName = 3;

    /// <summary>Name, Type.Member or Type::Member.</summary>
    public static bool IsSymbol(string pattern) => Bare().IsMatch(pattern) || Qualified().IsMatch(pattern);

    /// <summary>The card of one name: its definitions anywhere, its uses in the scope; null when the code defines no such name.</summary>
    public ToolOutcome? Card(string pattern, CardScope scope)
    {
        var definitions = Definitions(pattern, Everywhere(scope.Under));
        if (definitions.Count == 0)
        {
            return null;
        }

        var name = LastSegment(pattern);
        var uses = Uses(pattern, scope, definitions);
        var card = new StringBuilder($"{pattern}: symbol card. grep with raw true gives plain lines.\nDefined ({definitions.Count}):\n");
        foreach (var at in definitions.Take(MaxDefinitions))
        {
            card.Append("  ").Append(Describe(at)).Append('\n');
        }

        if (definitions.Count > MaxDefinitions)
        {
            card.Append($"  ... {definitions.Count - MaxDefinitions} more definitions not shown\n");
        }

        card.Append($"Read one whole with its doc comment: {Outlines.ReadCall(definitions[0].File.Path, "symbol", definitions[0].Definition.Qualified)}\n");

        var shown = Math.Min(uses.Count, options.CardUses);
        var calls = scope.Arguments is { } n ? $" by calls with {n} argument{(n == 1 ? "" : "s")}" : "";
        card.Append(uses.Count == 0 ? $"Used{calls}: nowhere in code{scope.Text}.\n" : $"Used{calls} in {Places(uses.Count)}{scope.Text}{(shown < uses.Count ? $", showing {shown}" : "")}:\n");
        foreach (var use in uses.Take(shown))
        {
            card.Append("  ").Append(use.Line).Append('\n');
        }

        if (shown < uses.Count)
        {
            card.Append($"  ... {uses.Count - shown} more uses not shown (give path to narrow)\n");
        }

        Mentions(name, scope, card);
        var lines = new List<ShownLines>();
        Bodies(card, definitions.Take(MaxDefinitions), scope, lines);
        return ToolOutcome.Ok(card.ToString()) with { Lines = lines };
    }

    /// <summary>
    /// The name a pattern written as its declaration asks for (<c>public double Quote</c>, <c>class Cart</c>): words before
    /// a name, one of them in the signature of a definition of that name. Null for anything else: <c>new Cart</c> and
    /// <c>return total</c> search code, and no signature of Cart or total holds new or return.
    /// </summary>
    public string? Declared(string pattern, string under = "")
    {
        var words = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length < 2 || !IsSymbol(words[^1]) || !words[..^1].All(w => Word().IsMatch(w)))
        {
            return null;
        }

        var before = words[..^1];
        return Definitions(words[^1], Everywhere(under)).Any(at => before.Any(w => HasWord(at.Definition.Signature, w))) ? words[^1] : null;
    }

    /// <summary>Some name of the pattern (a name, a declaration, a list of them) is defined in the files the scope holds.</summary>
    public bool DefinedIn(string pattern, CardScope scope)
    {
        foreach (var part in pattern.Split('|'))
        {
            var name = Declared(part, scope.Under) ?? part.Trim();
            if (IsSymbol(name) && Definitions(name, Everywhere(scope.Under)).Any(at => scope.Holds(at.File.Path)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A short card per name of <c>A|B|C</c> (each name or its declaration), or null when it is not a list of names or none is defined.</summary>
    public ToolOutcome? Multi(string pattern, CardScope scope)
    {
        var names = pattern.Split('|').Select(s => Declared(s, scope.Under) ?? s.Trim()).Where(s => s.Length > 0).Distinct().ToList();
        if (names.Count == 1)
        {
            // record Cart|class Cart: declarations of one name ask for its card.
            return IsSymbol(names[0]) ? Card(names[0], scope) : null;
        }

        if (names.Count > 8 || !names.All(IsSymbol))
        {
            return null;
        }

        var card = new StringBuilder($"{pattern}: one short symbol card per name. grep one name for its full card, raw true for plain lines.\n");
        var known = 0;
        DefinitionAt? first = null;
        var all = new List<DefinitionAt>();
        foreach (var name in names)
        {
            var definitions = Definitions(name, Everywhere(scope.Under));
            if (definitions.Count == 0)
            {
                card.Append($"{name}: not defined in code\n");
                continue;
            }

            known++;
            first ??= definitions[0];
            all.AddRange(definitions.Take(MaxBodiesPerName));
            var uses = Uses(name, scope, definitions);
            card.Append($"{name}: defined {string.Join("; ", definitions.Take(3).Select(Describe))}{(definitions.Count > 3 ? $"; {definitions.Count - 3} more" : "")}\n");
            var byFile = uses.GroupBy(u => u.Path).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key} ({g.Count()})");
            card.Append(uses.Count == 0 ? $"  used nowhere in code{scope.Text}\n" : $"  used in {Places(uses.Count)}{scope.Text}, most in {string.Join(", ", byFile)}\n");
        }

        if (first is { } read)
        {
            card.Append($"Read one whole with its doc comment: {Outlines.ReadCall(read.File.Path, "symbol", read.Definition.Qualified)}\n");
        }

        if (known == 0)
        {
            return null;
        }

        var lines = new List<ShownLines>();
        Bodies(card, all, scope, lines);
        return ToolOutcome.Ok(card.ToString()) with { Lines = lines };
    }

    // A search for a name with context wants its code: the definitions' lines, doc comments with them, while the card stays
    // within one answer; those left out are named with the read that gives each.
    private void Bodies(StringBuilder card, IEnumerable<DefinitionAt> definitions, CardScope scope, List<ShownLines> shown)
    {
        if (scope.Bodies <= 0)
        {
            return;
        }

        var texts = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var left = new List<DefinitionAt>();
        foreach (var at in definitions)
        {
            // The index may know files the tools may not read (a brief hidden from a reviewer) or that left the disk.
            if (!files.FileExists(at.File.Path))
            {
                continue;
            }

            if (!texts.TryGetValue(at.File.Path, out var lines))
            {
                texts[at.File.Path] = lines = TextFiles.Lines(text.DecodeText(files.Read(at.File.Path)).Text);
            }

            var first = Math.Max(1, Math.Min(at.Definition.FirstLine, lines.Length));
            var last = Math.Min(at.Definition.EndLine, lines.Length);
            var body = new StringBuilder($"--- {at.File.Path}:{first}-{last}  {at.Definition.Kind} {at.Definition.Qualified}\n");
            for (var n = first; n <= last; n++)
            {
                body.Append(n).Append('\t').Append(lines[n - 1]).Append('\n');
            }

            if (card.Length + body.Length > scope.Bodies)
            {
                left.Add(at);
                continue;
            }

            card.Append(body);
            shown.Add(new ShownLines(at.File.Path, first, lines[(first - 1)..last]));
        }

        if (left.Count > 0)
        {
            card.Append($"[left out, over one answer's size: {string.Join("; ", left.Take(MaxNamed).Select(at => Outlines.ReadCall(at.File.Path, "symbol", at.Definition.Qualified)))}"
                + $"{(left.Count > MaxNamed ? $"; {left.Count - MaxNamed} more" : "")}]\n");
        }
    }

    /// <summary>
    /// For a search that found nothing: where the code defines the names the pattern holds, which it may have written in
    /// another way than the code (another return type, another file); null when it holds no name the code defines.
    /// </summary>
    public string? Defined(string pattern, string under)
    {
        // The search may have looked in the wrong place: the names are looked up everywhere but in reference trees not asked for.
        var scope = Everywhere(under);
        var lines = new List<string>();
        foreach (var name in Identifier().Matches(pattern).Select(m => m.Value).Distinct(StringComparer.Ordinal))
        {
            if (code.IsKeyword(name) || Definitions(name, scope) is not { Count: > 0 } definitions)
            {
                continue;
            }

            lines.Add($"  {name}: {string.Join("; ", definitions.Take(3).Select(Describe))}{(definitions.Count > 3 ? $"; {definitions.Count - 3} more" : "")}");
            if (lines.Count == MaxNamed)
            {
                break;
            }
        }

        return lines.Count == 0 ? null : "\n[the code defines names of the pattern, maybe not as the pattern writes them:\n" + string.Join("\n", lines) + "]";
    }

    // Definitions are looked up in all the work's code: a path or glob that narrows the uses may miss where a name is defined.
    // Reference trees take part only when the search is under them (or under a folder containing them).
    private string Everywhere(string under)
    {
        if (under.Length == 0)
        {
            return "";
        }

        return code.ExternalMount(under) ?? (code.HasExternalUnder(under) ? under : "");
    }

    // What the tools may not read (a brief hidden from a reviewer, a file gone from the disk) no card shows.
    private List<DefinitionAt> Definitions(string pattern, string under) =>
        [.. code.Find(pattern.Replace("::", ".", StringComparison.Ordinal)).Where(a => Under(a.File.Path, under) && files.FileExists(a.File.Path))];

    /// <param name="query">The name as asked: a qualified one puts the uses that are surely of it first and leaves out those on a receiver of another type.</param>
    private List<(string Path, string Line)> Uses(string query, CardScope scope, List<DefinitionAt> definitions)
    {
        // A line that defines the name is no use of it, whichever definition of the name it holds.
        var defined = definitions.Concat(code.Find(LastSegment(query))).Select(d => (d.File.Path, d.Definition.Line)).ToHashSet();
        var uses = new List<(string, string)>();
        var qualified = !Bare().IsMatch(query);
        foreach (var r in code.References(query, scope.Under, MaxCounted, scope.Arguments))
        {
            if (defined.Contains((r.Path, r.Line)) || r.Why == "other type" || !scope.Takes(r.Path) || !files.FileExists(r.Path))
            {
                continue;
            }

            var owner = Owner(r.Path, r.Line);
            var loose = qualified && !r.Exact ? " (by name only)" : "";
            uses.Add((r.Path, $"{r.Path}:{r.Line}{(owner is null ? "" : $"  in {owner}")}{loose}: {Cut(r.Text.Trim())}"));
        }

        return uses;
    }

    // The innermost definition the line stands in.
    private string? Owner(string path, int line) =>
        code.File(path)?.Definitions.Where(d => d.Line <= line && line <= d.EndLine).MaxBy(d => d.Line)?.Qualified;

    private void Mentions(string name, CardScope scope, StringBuilder card)
    {
        var word = new Regex($@"\b{Regex.Escape(name)}\b", RegexOptions.CultureInvariant);
        var found = new List<string>();
        var total = 0;
        var paths = files.FileExists(scope.Under) ? [scope.Under] : files.Files(scope.Under);
        foreach (var path in paths.Where(p => !code.Indexes(p) && scope.Takes(p)).Order(StringComparer.Ordinal))
        {
            var content = files.Read(path);
            if (BinaryContent.Is(content))
            {
                continue;
            }

            var lines = TextFiles.Lines(text.DecodeText(content).Text);
            for (var i = 0; i < lines.Length; i++)
            {
                if (word.IsMatch(lines[i]) && ++total <= options.CardMentions)
                {
                    found.Add($"{path}:{i + 1}: {Cut(lines[i].Trim())}");
                }
            }
        }

        if (total == 0)
        {
            return;
        }

        card.Append($"Mentioned outside code: {total} line{(total == 1 ? "" : "s")}{(total > found.Count ? $", first {found.Count}" : "")}:\n");
        foreach (var line in found)
        {
            card.Append("  ").Append(line).Append('\n');
        }

        if (total > found.Count)
        {
            card.Append($"  ... {total - found.Count} more not shown\n");
        }
    }

    // Where, what, and as written: src/Cart.cs:9-13  method Shop.Cart.Total  public decimal Total()  // Sums the cart.
    private static string Describe(DefinitionAt at)
    {
        var d = at.Definition;
        var head = $"{at.File.Path}:{d.Line}{(d.EndLine > d.Line ? $"-{d.EndLine}" : "")}  {d.Kind} {d.Qualified}{(d.Signature.Length > 0 ? "  " + d.Signature : "")}";
        return Outlines.Fit(head, d.Summary, MaxLineChars);
    }

    // Reference trees take part only when the search is under them.
    private bool Under(string path, string under) => under.Length == 0
        ? !code.IsExternal(path)
        : path == under || path.StartsWith(under.TrimEnd('/') + "/", StringComparison.Ordinal);

    private static string LastSegment(string pattern) => (pattern.Split('.', ':').LastOrDefault(s => s.Length > 0) ?? "").TrimStart('~');

    private static bool HasWord(string text, string word)
    {
        for (var at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            var end = at + word.Length;
            if ((at == 0 || !IsWordChar(text[at - 1])) && (end == text.Length || !IsWordChar(text[end])))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string Places(int n) => n == 1 ? "1 place" : $"{n} places";

    private static string Cut(string line) => line.Length <= MaxLineChars ? line : line[..MaxLineChars] + "...";

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex Bare();

    // A name in a pattern: two characters at least, not an escape (\w, \d) or a part of one.
    [GeneratedRegex(@"(?<![\\\w])[A-Za-z_]\w+")]
    private static partial Regex Identifier();

    // Type.Member with a capital type (a lower-case dotted name is more often a key or a fact), or any scope::name.
    [GeneratedRegex(@"\A(?:[A-Z]\w*\.~?[A-Za-z_]\w*|[A-Za-z_]\w*(?:::~?[A-Za-z_]\w*)+)\z")]
    private static partial Regex Qualified();

    // A word of a declaration before its name: a modifier, a keyword, a type (List<int>, int[], T?, a::b).
    [GeneratedRegex(@"\A[A-Za-z_][\w<>\[\],.?*&:]*\z")]
    private static partial Regex Word();
}
