using System.Text;
using System.Text.RegularExpressions;
using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Engine;

/// <param name="Qualified">The name with its enclosing scopes and its own written qualifier: <c>ns::A::f</c>.</param>
/// <param name="EndLine">The last line of the definition's body, or of its statement when it has none.</param>
/// <param name="MinArguments">The fewest arguments a call passes, or -1 when the definition takes no parameter list.</param>
/// <param name="MaxArguments">The most arguments a call passes; <see cref="int.MaxValue"/> for a variadic one, -1 when unknown.</param>
/// <param name="Signature">The header as written, on one line, without attributes, body or value.</param>
/// <param name="Summary">The first sentence of the doc comment above it (or of its docstring); empty without one.</param>
/// <param name="DocLine">The first line of the doc comment and attributes above it, or of its statement; 0 when unknown.</param>
public sealed record Definition(
    string Kind, string Name, string Qualified, int Line, int EndLine, int MinArguments = -1, int MaxArguments = -1, string Signature = "", string Summary = "",
    int DocLine = 0)
{
    /// <summary>Where the definition starts with what documents it: its doc comment, attributes and the head of its statement.</summary>
    public int FirstLine => DocLine is > 0 and var first && first < Line ? first : Line;
}

/// <summary>Applies a language's definition rules to the statements of a file, first matching rule per statement.</summary>
public sealed partial class DefinitionFinder
{
    /// <summary>The most of a signature the index keeps; an outline shows less, by its setting.</summary>
    public const int MaxSignature = 400;

    /// <summary>The most of a summary the index keeps; an outline shows less, by its setting.</summary>
    public const int MaxSummary = 200;

    private const string TopLevel = "file";
    private const string FileNamespace = "namespace";
    private readonly (DefinitionRule Rule, TokenPattern Pattern, TokenPattern? After)[] rules;
    private readonly string separator;
    private readonly IReadOnlyList<string> implicitParameters;
    private readonly ParameterRules parameters;
    private readonly OutlineRules outline;
    private readonly IReadOnlyList<string> lineComments;
    private readonly IReadOnlyList<(string Open, string Close)> blockComments;
    private readonly bool indented;

    public DefinitionFinder(LanguageDefinition language)
    {
        rules = [.. language.Definitions.Select(r => (r, new TokenPattern(r.Pattern, language), r.After is null ? null : new TokenPattern(r.After, language)))];
        separator = language.Qualifiers.Count > 0 ? language.Qualifiers[0] : ".";
        implicitParameters = language.ImplicitParameters;
        parameters = language.Parameters;
        outline = language.Outline;
        lineComments = language.LineComments;
        blockComments = language.BlockComments;
        indented = language.Blocks == BlockStyle.Indent;
    }

    public List<Definition> Find(FileStructure structure)
    {
        var statements = structure.Statements;
        var owners = new (string Kind, string Scope)[statements.Count];
        // A namespace declared without a body (C#'s "namespace A.B;") holds the statements after it at its level.
        var carried = new Dictionary<int, (string Kind, string Scope)>();
        var found = new List<Definition>();
        var text = structure.Text;
        var lineStarts = LineStarts(text);
        for (var s = 0; s < statements.Count; s++)
        {
            var statement = statements[s];
            var (parentKind, scope) = carried.TryGetValue(statement.Parent, out var held) ? held
                : statement.Parent < 0 ? (TopLevel, "") : owners[statement.Parent];
            owners[s] = (parentKind, scope);
            var tokens = structure.TokensOf(statement);
            foreach (var (rule, pattern, after) in rules)
            {
                if ((after is not null && (statement.Follows < 0
                        || after.Match(structure.TokensOf(statements[statement.Follows]), text, 0, toEnd: false, out _) < 0))
                    || rule.Directive != statement.IsDirective
                    || (rule.Body == BodyRule.Required && !statement.Opens)
                    || (rule.Body == BodyRule.None && statement.Opens)
                    || (rule.Inside.Count > 0 && !rule.Inside.Contains(parentKind)))
                {
                    continue;
                }

                var before = found.Count;
                var matched = false;
                if (rule.Group is { } group)
                {
                    if (GroupLines(tokens, text, group) is not { } lines)
                    {
                        continue;
                    }

                    foreach (var (start, end) in lines)
                    {
                        matched |= Add(found, pattern, rule, tokens[start..end], structure, scope, s, lineStarts);
                    }
                }
                else if (rule.Split is { } split)
                {
                    foreach (var (start, end) in Parts(tokens, text, split))
                    {
                        matched |= Add(found, pattern, rule, tokens[start..end], structure, scope, s, lineStarts);
                    }
                }
                else
                {
                    matched = Add(found, pattern, rule, tokens, structure, scope, s, lineStarts);
                }

                if (matched)
                {
                    owners[s] = (rule.Kind, rule.Scope && statement.Opens && found.Count > before ? found[before].Qualified : scope);
                    if (rule.Scope && !statement.Opens && rule.Kind == FileNamespace && found.Count > before)
                    {
                        carried[statement.Parent] = (rule.Kind, found[before].Qualified);
                    }

                    break;
                }
            }
        }

        return found;
    }

    private bool Add(
        List<Definition> found, TokenPattern pattern, DefinitionRule rule, ReadOnlySpan<Token> tokens, FileStructure structure, string scope, int s, List<int> lines)
    {
        var text = structure.Text;
        var statement = structure.Statements[s];
        tokens = tokens[..Cut(tokens, text, rule.Cut)];
        if (Find(pattern, rule.Anchor, tokens, text) is not { } name || Excluded(tokens[..name.Start], text, rule.Exclude))
        {
            return false;
        }

        if (pattern.Captures)
        {
            var written = name.Qualifier.Length > 0 ? name.Qualifier + name.Separator + name.Name : name.Name;
            var qualified = scope.Length > 0 ? scope + separator + written : written;
            var (min, max) = Arguments.OfDefinition(tokens, text, name.End, implicitParameters, parameters);
            var (summary, top) = Summary(tokens[0], structure, s, lines);
            found.Add(new Definition(rule.Kind, name.Name, qualified, tokens[name.Start].Line, statement.EndLine, min, max,
                Signature(tokens, name, text, statement.Opens), summary, top));
        }

        return true;
    }

    private static NameMatch? Find(TokenPattern pattern, Anchor anchor, ReadOnlySpan<Token> tokens, string text)
    {
        if (anchor == Anchor.Whole)
        {
            return pattern.Match(tokens, text, 0, toEnd: true, out var whole) >= 0 ? whole : null;
        }

        if (anchor == Anchor.Start)
        {
            return pattern.Match(tokens, text, 0, toEnd: false, out var atStart) >= 0 ? atStart : null;
        }

        var depth = 0;
        for (var k = 0; k < tokens.Length; k++)
        {
            if (depth == 0)
            {
                if (pattern.Match(tokens, text, k, anchor == Anchor.End, out var name) >= 0)
                {
                    return name;
                }
            }

            depth += Depth(tokens[k], text);
        }

        return null;
    }

    private static int Cut(ReadOnlySpan<Token> tokens, string text, IReadOnlyList<string> cut)
    {
        if (cut.Count == 0)
        {
            return tokens.Length;
        }

        var depth = 0;
        for (var k = 0; k < tokens.Length; k++)
        {
            if (depth == 0 && tokens[k].Kind == TokenKind.Symbol)
            {
                foreach (var word in cut)
                {
                    if (text.AsSpan(tokens[k].Start, tokens[k].Length).SequenceEqual(word))
                    {
                        return k;
                    }
                }
            }

            depth += Depth(tokens[k], text);
        }

        return tokens.Length;
    }

    // Words inside a type's arguments (std::function<void(int)>) are no reason to exclude.
    private static bool Excluded(ReadOnlySpan<Token> tokens, string text, IReadOnlyList<string> exclude)
    {
        if (exclude.Count == 0)
        {
            return false;
        }

        var depth = 0;
        var angles = 0;
        foreach (var token in tokens)
        {
            if (depth == 0 && angles == 0)
            {
                foreach (var word in exclude)
                {
                    if (text.AsSpan(token.Start, token.Length).SequenceEqual(word))
                    {
                        return true;
                    }
                }
            }

            depth += Depth(token, text);
            angles += token.Kind == TokenKind.Symbol && token.Length == 1
                ? text[token.Start] == '<' ? 1 : text[token.Start] == '>' && angles > 0 ? -1 : 0
                : 0;
        }

        return false;
    }

    // "const (" then "A = 1" and "B = 2" on lines of their own, then ")": each line a declaration; null when the statement is no such group.
    private static List<(int Start, int End)>? GroupLines(ReadOnlySpan<Token> tokens, string text, string word)
    {
        if (tokens.Length < 3 || !text.AsSpan(tokens[0].Start, tokens[0].Length).SequenceEqual(word)
            || tokens[1].Kind != TokenKind.Symbol || text[tokens[1].Start] != '(')
        {
            return null;
        }

        var close = tokens[^1].Kind == TokenKind.Symbol && text[tokens[^1].Start] == ')' ? tokens.Length - 1 : tokens.Length;
        var lines = new List<(int, int)>();
        var depth = 0;
        var start = 2;
        for (var k = 2; k < close; k++)
        {
            if (depth == 0 && k > start && tokens[k].Line > tokens[k - 1].Line)
            {
                lines.Add((start, k));
                start = k;
            }

            depth += Depth(tokens[k], text);
        }

        if (close > start)
        {
            lines.Add((start, close));
        }

        return lines;
    }

    private static List<(int Start, int End)> Parts(ReadOnlySpan<Token> tokens, string text, string separator)
    {
        var parts = new List<(int, int)>();
        var depth = 0;
        var start = 0;
        for (var k = 0; k < tokens.Length; k++)
        {
            if (depth == 0 && tokens[k].Kind == TokenKind.Symbol && text.AsSpan(tokens[k].Start, tokens[k].Length).SequenceEqual(separator))
            {
                parts.Add((start, k));
                start = k + 1;
            }

            // Angle brackets count here: a comma in A<B, C> does not separate declarations.
            depth += Depth(tokens[k], text) + (tokens[k].Kind == TokenKind.Symbol && tokens[k].Length == 1
                ? text[tokens[k].Start] == '<' ? 1 : text[tokens[k].Start] == '>' && depth > 0 ? -1 : 0
                : 0);
        }

        parts.Add((start, tokens.Length));
        return parts;
    }

    private string Signature(ReadOnlySpan<Token> tokens, NameMatch name, string text, bool opens)
    {
        var first = Math.Min(SkipAttributes(tokens, text), name.Start);
        // An indented block's header ends with the ":" that opens it (class Cart:), which is no part of the signature.
        var end = opens && indented && tokens.Length > name.End && IsSymbol(tokens[^1], text, ":") ? tokens.Length - 1 : tokens.Length;
        var depth = 0;
        var angles = 0;
        for (var k = 0; k < end; k++)
        {
            // Only after the name, outside brackets: "x => x * 2" inside a parameter list or Func<int, int> is no body.
            if (k >= name.End && depth == 0 && angles == 0 && tokens[k].Kind == TokenKind.Symbol && IsAny(tokens[k], text, outline.Cut))
            {
                end = k;
                break;
            }

            depth += Depth(tokens[k], text);
            angles = Math.Max(0, angles + Angles(tokens[k], text));
        }

        var signature = new StringBuilder();
        var after = -1;
        for (var k = first; k < end && signature.Length <= MaxSignature; k++)
        {
            if (tokens[k].Kind is TokenKind.Newline or TokenKind.Directive or TokenKind.DirectiveEnd)
            {
                continue;
            }

            // Whatever stood between two tokens (spaces, a line break, a comment) is one space.
            signature.Append(after >= 0 && tokens[k].Start > after ? " " : "").Append(text.AsSpan(tokens[k].Start, tokens[k].Length));
            after = tokens[k].Start + tokens[k].Length;
        }

        return Capped(signature.ToString(), MaxSignature);
    }

    // Leading attributes and annotations: [Fact], #[derive(Debug)], @Override, @app.route("/").
    private int SkipAttributes(ReadOnlySpan<Token> tokens, string text)
    {
        var k = 0;
        while (k < tokens.Length && Attribute(tokens[k], text) is { } mark)
        {
            if (mark[^1] is '[' or '(' or '{')
            {
                var depth = 0;
                var opened = false;
                do
                {
                    depth += Depth(tokens[k], text);
                    opened |= depth > 0;
                    k++;
                }
                while (k < tokens.Length && (!opened || depth > 0));
                continue;
            }

            k += tokens[k].Length == mark.Length && k + 1 < tokens.Length && tokens[k + 1].Kind == TokenKind.Identifier ? 2 : 1;
            while (k + 1 < tokens.Length && IsSymbol(tokens[k], text, ".") && tokens[k + 1].Kind == TokenKind.Identifier)
            {
                k += 2;
            }

            if (k < tokens.Length && IsSymbol(tokens[k], text, "("))
            {
                var depth = 0;
                do
                {
                    depth += Depth(tokens[k], text);
                    k++;
                }
                while (k < tokens.Length && depth > 0);
            }
        }

        return k;
    }

    private string? Attribute(Token token, string text)
    {
        foreach (var mark in outline.Attributes)
        {
            if (text.AsSpan(token.Start).StartsWith(mark, StringComparison.Ordinal))
            {
                return mark;
            }
        }

        return null;
    }

    /// <returns>The first sentence of the doc comment (or docstring), and the first line of the comment and attributes above the start.</returns>
    private (string Text, int Top) Summary(Token start, FileStructure structure, int s, List<int> lines)
    {
        var text = structure.Text;
        var docstring = outline.Docstring ? Docstring(structure, s) : "";

        // Only a definition that starts its line has the lines above it to itself.
        var lineStart = lines[start.Line - 1];
        if (!text.AsSpan(lineStart, start.Start - lineStart).IsWhiteSpace())
        {
            return (docstring, start.Line);
        }

        var above = start.Line - 1;
        while (above >= 1 && Line(text, lines, above).TrimStart() is var attribute && attribute.Length > 0 && Attribute(attribute))
        {
            above--;
        }

        var (comment, top) = above < 1 ? ("", above + 1) : Comment(text, lines, above);
        return (docstring.Length > 0 ? docstring : comment, top);
    }

    /// <summary>The doc comment that ends on line <paramref name="above"/>: its sentence and first line; none starts below it.</summary>
    private (string Text, int Top) Comment(string text, List<int> lines, int above)
    {

        var last = Line(text, lines, above).Trim();
        foreach (var (open, close) in blockComments)
        {
            if (!last.EndsWith(close, StringComparison.Ordinal))
            {
                continue;
            }

            for (var first = above; first >= 1; first--)
            {
                var opening = Line(text, lines, first).TrimStart();
                // A close above the comment's last line ends another comment: this one did not open above it.
                if (first < above && opening.Contains(close, StringComparison.Ordinal))
                {
                    break;
                }

                if (opening.StartsWith(open, StringComparison.Ordinal))
                {
                    return (Sentence(BlockLines(text, lines, first, above, open, close)), first);
                }

                // Opened after code on its line (x = 1; /* note */): a note on that code, no doc comment.
                if (opening.Contains(open, StringComparison.Ordinal))
                {
                    break;
                }
            }
        }

        foreach (var marker in lineComments)
        {
            if (!last.StartsWith(marker, StringComparison.Ordinal))
            {
                continue;
            }

            var comment = new List<string>();
            var n = above;
            for (; n >= 1 && Line(text, lines, n).Trim() is var line && line.StartsWith(marker, StringComparison.Ordinal); n--)
            {
                comment.Add(line[marker.Length..].TrimStart(marker.ToCharArray()));
            }

            comment.Reverse();
            return (Sentence(comment), n + 1);
        }

        return ("", above + 1);
    }

    private bool Attribute(string line)
    {
        foreach (var mark in outline.Attributes)
        {
            if (line.StartsWith(mark, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // /** first line
    //  * more */: the text between the marks, without the decoration that repeats the opening's last character.
    private static List<string> BlockLines(string text, List<int> lines, int first, int last, string open, string close)
    {
        var decoration = char.IsLetterOrDigit(open[^1]) ? '\0' : open[^1];
        var result = new List<string>();
        for (var n = first; n <= last; n++)
        {
            var line = Line(text, lines, n).Trim();
            if (n == first)
            {
                line = line[(line.IndexOf(open, StringComparison.Ordinal) + open.Length)..];
            }

            if (n == last && line.LastIndexOf(close, StringComparison.Ordinal) is var at and >= 0)
            {
                line = line[..at];
            }

            result.Add(line.Trim().TrimStart(decoration));
        }

        return result;
    }

    // A string that starts the body: def f(): """Does this.""".
    private string Docstring(FileStructure structure, int s)
    {
        var statements = structure.Statements;
        if (!statements[s].Opens || s + 1 >= statements.Count || statements[s + 1].Parent != s)
        {
            return "";
        }

        var tokens = structure.TokensOf(statements[s + 1]);
        if (tokens.Length == 0 || tokens[0].Kind != TokenKind.StringLiteral)
        {
            return "";
        }

        var literal = structure.Text.AsSpan(tokens[0].Start, tokens[0].Length);
        while (literal.Length > 0 && char.IsLetter(literal[0]))
        {
            literal = literal[1..];
        }

        return literal.Length == 0 ? "" : Sentence([.. literal.Trim(literal[0]).ToString().Split('\n')]);
    }

    private string Sentence(List<string> comment)
    {
        if (outline.Markup == "xml")
        {
            comment = Xml(string.Join('\n', comment));
        }

        var paragraph = new StringBuilder();
        foreach (var raw in comment)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                if (paragraph.Length > 0)
                {
                    break;
                }

                continue;
            }

            paragraph.Append(paragraph.Length > 0 ? " " : "").Append(line);
        }

        var text = Spaces().Replace(paragraph.ToString(), " ");
        var end = SentenceEnd().Match(text);
        return Capped(end.Success ? text[..(end.Index + 1)] : text, MaxSummary);
    }

    // <summary>Finds <see cref="T:A.B"/> by <paramref name="x"/>.</summary>: Finds A.B by x.
    private static List<string> Xml(string comment)
    {
        var open = comment.IndexOf("<summary>", StringComparison.Ordinal);
        if (open >= 0)
        {
            var close = comment.IndexOf("</summary>", open, StringComparison.Ordinal);
            comment = close > open ? comment[(open + "<summary>".Length)..close] : comment[(open + "<summary>".Length)..];
        }

        comment = XmlReference().Replace(comment, m => m.Groups["value"].Value is var value && value.Length > 2 && value[1] == ':' ? value[2..] : value);
        comment = XmlTag().Replace(comment, "").Replace("&lt;", "<", StringComparison.Ordinal).Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
        return [.. comment.Split('\n')];
    }

    private static string Capped(string text, int limit) => text.Length <= limit ? text : text[..(limit - 1)] + "\u2026";

    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1))
        {
            starts.Add(i + 1);
        }

        return starts;
    }

    /// <param name="line">One-based, as tokens count lines.</param>
    private static string Line(string text, List<int> lines, int line)
    {
        var start = lines[line - 1];
        var end = line < lines.Count ? lines[line] : text.Length;
        return text[start..end].TrimEnd('\r', '\n');
    }

    private static bool IsAny(Token token, string text, IReadOnlyList<string> words)
    {
        foreach (var word in words)
        {
            if (text.AsSpan(token.Start, token.Length).SequenceEqual(word))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSymbol(Token token, string text, string symbol) =>
        token.Kind == TokenKind.Symbol && text.AsSpan(token.Start, token.Length).SequenceEqual(symbol);

    // A < opens a type's arguments, a run of > closes as many (List<List<int>>).
    private static int Angles(Token token, string text)
    {
        if (token.Kind != TokenKind.Symbol)
        {
            return 0;
        }

        var span = text.AsSpan(token.Start, token.Length);
        return span is "<" ? 1 : span.Length > 0 && !span.ContainsAnyExcept('>') ? -span.Length : 0;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[.!?](?=\s|$)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"<\w+\s+(?:cref|name|langword|href)\s*=\s*""(?<value>[^""]*)""\s*/>")]
    private static partial Regex XmlReference();

    [GeneratedRegex(@"</?[A-Za-z][^>]*>")]
    private static partial Regex XmlTag();

    private static int Depth(Token token, string text) =>
        token.Kind != TokenKind.Symbol || token.Length != 1 ? 0 : text[token.Start] switch
        {
            '(' or '[' or '{' => 1,
            ')' or ']' or '}' => -1,
            _ => 0,
        };
}
