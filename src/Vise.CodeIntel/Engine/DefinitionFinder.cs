using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Engine;

/// <param name="Qualified">The name with its enclosing scopes and its own written qualifier: <c>ns::A::f</c>.</param>
/// <param name="EndLine">The last line of the definition's body, or of its statement when it has none.</param>
/// <param name="MinArguments">The fewest arguments a call passes, or -1 when the definition takes no parameter list.</param>
/// <param name="MaxArguments">The most arguments a call passes; <see cref="int.MaxValue"/> for a variadic one, -1 when unknown.</param>
public sealed record Definition(string Kind, string Name, string Qualified, int Line, int EndLine, int MinArguments = -1, int MaxArguments = -1);

/// <summary>Applies a language's definition rules to the statements of a file, first matching rule per statement.</summary>
public sealed class DefinitionFinder
{
    private const string TopLevel = "file";
    private const string FileNamespace = "namespace";
    private readonly (DefinitionRule Rule, TokenPattern Pattern, TokenPattern? After)[] rules;
    private readonly string separator;
    private readonly IReadOnlyList<string> implicitParameters;
    private readonly ParameterRules parameters;

    public DefinitionFinder(LanguageDefinition language)
    {
        rules = [.. language.Definitions.Select(r => (r, new TokenPattern(r.Pattern, language), r.After is null ? null : new TokenPattern(r.After, language)))];
        separator = language.Qualifiers.Count > 0 ? language.Qualifiers[0] : ".";
        implicitParameters = language.ImplicitParameters;
        parameters = language.Parameters;
    }

    public List<Definition> Find(FileStructure structure)
    {
        var statements = structure.Statements;
        var owners = new (string Kind, string Scope)[statements.Count];
        // A namespace declared without a body (C#'s "namespace A.B;") holds the statements after it at its level.
        var carried = new Dictionary<int, (string Kind, string Scope)>();
        var found = new List<Definition>();
        var text = structure.Text;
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
                        matched |= Add(found, pattern, rule, tokens[start..end], text, scope, statement);
                    }
                }
                else if (rule.Split is { } split)
                {
                    foreach (var (start, end) in Parts(tokens, text, split))
                    {
                        matched |= Add(found, pattern, rule, tokens[start..end], text, scope, statement);
                    }
                }
                else
                {
                    matched = Add(found, pattern, rule, tokens, text, scope, statement);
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

    private bool Add(List<Definition> found, TokenPattern pattern, DefinitionRule rule, ReadOnlySpan<Token> tokens, string text, string scope, Statement statement)
    {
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
            found.Add(new Definition(rule.Kind, name.Name, qualified, tokens[name.Start].Line, statement.EndLine, min, max));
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

    private static int Depth(Token token, string text) =>
        token.Kind != TokenKind.Symbol || token.Length != 1 ? 0 : text[token.Start] switch
        {
            '(' or '[' or '{' => 1,
            ')' or ']' or '}' => -1,
            _ => 0,
        };
}
