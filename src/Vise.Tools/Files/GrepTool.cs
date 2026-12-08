using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Text;

namespace Vise.Tools.Files;

public sealed class GrepTool : ITool
{
    public const int MaxPatterns = 8;
    private const int MaxSummaryFiles = 40;
    private const int MinFirstMatches = 2_500;
    private const int MaxHintFiles = 12;
    private const int MaxHintMatches = 300;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    // An optional hint after a zero-match search must never turn a 1ms single-file grep into a minute-long scan.
    private static readonly TimeSpan HintBudget = TimeSpan.FromSeconds(1);
    private readonly IWorkspaceFiles files;
    private readonly GrepOptions options;
    private readonly GrepSearch search;
    private readonly SymbolCards? cards;
    private readonly Writers? writers;
    private readonly CodeIndex? code;

    public GrepTool(IWorkspaceFiles files, SourceText? decoder = null, CodeIndex? code = null, GrepOptions? options = null)
    {
        var text = decoder ?? SourceText.Utf8Only;
        this.files = files;
        this.options = options ?? new GrepOptions();
        search = new GrepSearch(files, text, this.options, new Annotations(this.options.Annotate));
        cards = code is not null && this.options.SymbolCards ? new SymbolCards(files, code, text, this.options) : null;
        writers = code is null ? null : new Writers(files, code);
        this.code = code;
        Schema = new(
            "grep",
            "Search file contents with a .NET regular expression. Returns path:line: text, at most "
            + $"{this.options.MaxPerFile} matches per file and about {this.options.BudgetChars / 1000} KB in all; a broader search returns "
            + "matches per file instead, so search narrowly. "
            + (this.options.Annotate.Count > 0 ? "A match in a structured file shows the named block it stands in (<- name). " : "")
            + (cards is null ? "" : "A bare name (Total, Prices.Total, game::Player), a list of them (A|B) or a declaration (public long Total) "
                + "returns a symbol card: where it is defined anywhere, then its uses (under path, in glob) with the member each stands in; with "
                + "context, the definitions' lines too; writes true: where it is changed and who calls the functions that change it; "
                + "arguments N: only calls with N arguments; raw true returns plain lines instead. ")
            + "path limits the search to a file or folder (including read-only mounted trees); glob filters files (*.cs matches in any "
            + "folder); context adds lines around each match.",
            (JsonObject)JsonNode.Parse($$$"""
                {"type":"object","properties":{
                  "pattern":{"type":"string"},
                  "more_patterns":{"type":"array","items":{"type":"string"},"description":"Further patterns searched in the same call with the same path, glob and options (up to {{{MaxPatterns}}} in all); the answer is headed by pattern."},
                  "path":{"type":"string"},
                  "glob":{"type":"string"},
                  "context":{"type":"integer"},
                  "ignore_case":{"type":"boolean"},
                  "fixed_string":{"type":"boolean"},
                  "raw":{"type":"boolean"},
                  "writes":{"type":"boolean","description":"For a name: where it is changed (assigned, incremented), in which function, and who calls those."},
                  "arguments":{"type":"integer","description":"For a name: only its uses that call it with this many arguments."}},
                 "required":["pattern"]}
                """)!);
    }

    public ToolSchema Schema { get; }

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        List<string> patterns =
        [
            ToolInput.RequiredString(input, "pattern"),
            .. input["more_patterns"] is JsonArray more ? more.Select(p => p?.ToString() ?? "").Where(p => p.Length > 0) : [],
        ];
        if (patterns.Count > MaxPatterns)
        {
            return Task.FromResult(ToolOutcome.Error($"at most {MaxPatterns} patterns per call"));
        }

        var under = files.Normalize(ToolInput.String(input, "path"));
        if (under.Length > 0 && !files.FileExists(under) && !files.DirectoryExists(under))
        {
            return Task.FromResult(ToolOutcome.Error($"no file or folder {under}"));
        }

        if (patterns.Count == 1)
        {
            return Task.FromResult(Bounded(() => Answer(patterns[0], under, input, options.BudgetChars, cancellationToken)));
        }

        var budget = Math.Max(MinFirstMatches, options.BudgetChars / patterns.Count);
        var output = new StringBuilder();
        var failed = 0;
        // The lines a card shows (its definitions' bodies) are above for every pattern, as for one.
        var lines = new List<ShownLines>();
        foreach (var pattern in patterns)
        {
            var answer = Bounded(() => Answer(pattern, under, input, budget, cancellationToken));
            failed += answer.IsError ? 1 : 0;
            lines.AddRange(answer.Lines);
            output.Append("=== ").Append(pattern).Append('\n').Append(answer.Content.TrimEnd('\n')).Append("\n\n");
        }

        return Task.FromResult(failed == patterns.Count ? ToolOutcome.Error(output.ToString()) : ToolOutcome.Ok(output.ToString()) with { Lines = lines });
    }

    // A pattern that backtracks without end on some line is stopped by its timeout and said to be too slow.
    private static ToolOutcome Bounded(Func<ToolOutcome> answer)
    {
        try
        {
            return answer();
        }
        catch (RegexMatchTimeoutException)
        {
            return ToolOutcome.Error("the pattern took too long on some line: make it simpler (fewer nested repeats) or use fixed_string");
        }
    }

    private ToolOutcome Answer(string pattern, string under, JsonObject input, int budget, CancellationToken cancellationToken)
    {
        var glob = ToolInput.String(input, "glob") is { Length: > 0 } g ? g : null;
        var context = Math.Clamp(ToolInput.Int(input, "context") ?? 0, 0, options.MaxContext);
        var ignoreCase = ToolInput.Bool(input, "ignore_case");
        var fixedString = ToolInput.Bool(input, "fixed_string");
        var writes = ToolInput.Bool(input, "writes");
        var arguments = ToolInput.Int(input, "arguments");
        if (writes || arguments is not null)
        {
            // Who changes a name, and calls with a count of arguments, are questions about a name, answered from the code index.
            if (writers is null || (!writes && cards is null))
            {
                return ToolOutcome.Error(writers is null
                    ? "writes and arguments need the code index, which this search has not"
                    : "arguments need symbol cards, which the project turned off (tools.grep.symbolCards)");
            }

            if ((SymbolCards.IsSymbol(pattern) ? pattern : cards?.Declared(pattern, under)) is not { } asked)
            {
                return ToolOutcome.Error($"writes and arguments take one name (Total, Cart.Total), not {pattern}");
            }

            var named = new CardScope(under, glob, context > 0 ? budget : 0, arguments);
            return writes
                ? ToolOutcome.Ok(writers.Report(asked, named, cancellationToken))
                : cards!.Card(asked, named) ?? ToolOutcome.Ok($"no definition of {asked} in code; grep it without arguments to find its text");
        }

        // A path or glob narrows where the card looks for uses; where a name is defined is looked up everywhere. Context asks
        // for the code around a name: the card brings its definitions' lines. A search only of files the index does not read
        // (YAML, Markdown) is a search of their text, and a name searched with context where it is only used asks for the
        // lines around those uses: both get plain lines.
        List<string>? listed = null;
        List<string> Listed() => listed ??= Paths(under, glob);
        var scope = new CardScope(under, glob, context > 0 ? budget : 0);
        if (cards is not null && !ToolInput.Bool(input, "raw") && !ignoreCase && (!scope.Narrowed || Listed().Any(code!.Indexes)))
        {
            var name = fixedString ? null : cards.Declared(pattern, under);
            var asksCard = context == 0 || !scope.Narrowed || name is not null || cards.DefinedIn(pattern, scope);
            if (asksCard && SymbolCards.IsSymbol(pattern) && cards.Card(pattern, scope) is { } card)
            {
                return card;
            }

            if (name is not null && cards.Card(name, scope) is { } declared)
            {
                return declared;
            }

            if (asksCard && !fixedString && pattern.Contains('|', StringComparison.Ordinal) && cards.Multi(pattern, scope) is { } multi)
            {
                return multi;
            }
        }

        if (Compile(pattern, fixedString, ignoreCase, out var error) is not { } regex)
        {
            return ToolOutcome.Error($"bad pattern: {error}");
        }

        var paths = Listed();
        var found = search.Run(regex, paths, context, countOnly: false, cancellationToken);
        if (found.Counts.Count == 0)
        {
            return ToolOutcome.Ok("no matches" + Hint(pattern, under, glob, fixedString, ignoreCase, cancellationToken) + cards?.Defined(pattern, under));
        }

        if (found.Text.Length <= budget)
        {
            return ToolOutcome.Ok(found.Text + Capped(found));
        }

        var bare = context > 0 ? search.Run(regex, paths, 0, countOnly: false, cancellationToken) : found;
        if (context > 0 && bare.Text.Length <= budget)
        {
            // With context the answer is several times the matches; the matching lines alone mostly fit.
            return ToolOutcome.Ok($"[context left out: with it the result is {found.Text.Length / 1024} KB, over the limit. These are the matching "
                + "lines alone; read the ranges you need, or grep one file with context.]\n" + bare.Text + Capped(bare));
        }

        return ToolOutcome.Ok(Summary(bare, budget));
    }

    private static string Summary(GrepSearch.Result found, int budget)
    {
        var byCount = found.Counts.OrderByDescending(c => c.Matches).ThenBy(c => c.Path, StringComparer.Ordinal).ToList();
        var text = new StringBuilder($"Too many results ({found.Matches} matches in {byCount.Count} files). Narrow the search: a single pattern, "
            + "a path to one folder or file, a glob, less context. Matches per file:\n");
        foreach (var (path, matches) in byCount.Take(MaxSummaryFiles))
        {
            text.Append($"  {matches,4}  {path}\n");
        }

        if (byCount.Count > MaxSummaryFiles)
        {
            text.Append($"  ... {byCount.Count - MaxSummaryFiles} more files\n");
        }

        // The first matches fill what is left of a normal answer.
        var room = Math.Min(found.Text.Length, Math.Max(MinFirstMatches, budget - text.Length));
        if (room < found.Text.Length && found.Text.LastIndexOf('\n', room - 1) is var end and > 0)
        {
            room = end + 1;
        }

        return text.Append("\nFirst matches:\n").Append(found.Text[..room]).Append(room < found.Text.Length ? "[...]\n" : "").ToString();
    }

    private string Capped(GrepSearch.Result found)
    {
        var over = found.Counts.Where(c => c.Matches > options.MaxPerFile).ToList();
        return over.Count == 0
            ? ""
            : $"[only the first {options.MaxPerFile} matches per file are shown; all of them: "
                + string.Join("; ", over.Take(10).Select(c => $"{c.Path}: {c.Matches} matches")) + (over.Count > 10 ? $"; {over.Count - 10} more files" : "") + "]\n";
    }

    /// <summary>What an empty search would have found one step away: in any case, or outside the path and glob given.</summary>
    private string Hint(string pattern, string under, string? glob, bool fixedString, bool ignoreCase, CancellationToken cancellationToken)
    {
        if (!ignoreCase && Compile(pattern, fixedString, ignoreCase: true, out _) is { } anyCase
            && Probe(anyCase, Paths(under, glob), "with ignore_case there are", cancellationToken) is { Length: > 0 } hint)
        {
            return hint;
        }

        if ((under.Length > 0 || glob is not null) && Compile(pattern, fixedString, ignoreCase, out _) is { } same)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(HintBudget);
            try
            {
                return Probe(same, Paths("", null), "outside the path and glob you gave, the workspace has", budget.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return "";
            }
        }

        return "";
    }

    private string Probe(Regex regex, IEnumerable<string> paths, string label, CancellationToken cancellationToken)
    {
        var counts = search.Run(regex, paths, 0, countOnly: true, cancellationToken, maxFiles: MaxHintFiles + 1, maxMatches: MaxHintMatches + 1)
            .Counts.OrderByDescending(c => c.Matches).ToList();
        var total = counts.Sum(c => c.Matches);
        if (counts.Count is 0 or > MaxHintFiles || total > MaxHintMatches)
        {
            return "";
        }

        return $"\n[{label}: {total} match{(total == 1 ? "" : "es")} - {string.Join(", ", counts.Take(6).Select(c => $"{c.Path} ({c.Matches})"))}"
            + (counts.Count > 6 ? $", {counts.Count - 6} more files" : "") + "]";
    }

    private List<string> Paths(string under, string? glob)
    {
        var takes = glob is null ? null : Glob.Matcher(glob);
        var all = files.FileExists(under) ? [under] : files.Files(under);
        return [.. all.Where(p => takes is null || takes(p)).Order(StringComparer.Ordinal)];
    }

    private static Regex? Compile(string pattern, bool fixedString, bool ignoreCase, out string? error)
    {
        error = null;
        try
        {
            var options = (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant;
            return new Regex(fixedString ? Regex.Escape(pattern) : pattern, options, RegexTimeout);
        }
        catch (ArgumentException e)
        {
            error = e.Message;
            return null;
        }
    }
}
