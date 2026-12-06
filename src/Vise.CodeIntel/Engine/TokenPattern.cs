using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Engine;

/// <summary>
/// A captured name: its tokens, the name itself, the qualifier written before it (<c>A::B</c> in <c>A::B::f</c>) and the
/// separator between them as written.
/// </summary>
public readonly record struct NameMatch(int Start, int End, string Name, string Qualifier, string Separator = "", string Type = "");

/// <summary>
/// A pattern over tokens, space-separated elements:
/// <list type="bullet">
/// <item><c>{name}</c> captures the defined name (never a keyword); <c>{name:word}</c> any word, keywords included;
/// <c>{name:qualified}</c> takes <c>A::B::f</c>, <c>~A</c>, <c>operator ==</c> too; <c>{name:scoped}</c> only a name
/// with a qualifier.</item>
/// <item><c>{ident}</c> any identifier, keywords included; <c>{ident:qualified}</c> a qualified one; <c>{literal}</c> a
/// number or a string; <c>{type}</c> a qualified type name, captured as the declared type.</item>
/// <item><c>(...)</c>, <c>[...]</c>, <c>{...}</c>, <c>&lt;...&gt;</c> a balanced group.</item>
/// <item><c>*</c> any tokens, as few as possible.</item>
/// <item><c>a|b</c> one of the words or symbols; anything else is itself.</item>
/// <item>A trailing <c>?</c> makes the element optional; a leading <c>\</c> makes it a plain token (<c>\*</c>, <c>\?</c>).</item>
/// <item><c>{owner}</c> a parenthesised receiver (<c>(c *Cart)</c>): its type becomes the name's qualifier.</item>
/// <item>Names never start with the language's annotation mark: such a word is an annotation.</item>
/// </list>
/// </summary>
public sealed class TokenPattern
{
    private enum Kind
    {
        Literal,
        Name,
        WordName,
        QualifiedName,
        ScopedName,
        Ident,
        QualifiedIdent,
        Value,
        TypeName,
        Group,
        Any,
        Owner,
    }

    private readonly record struct Element(Kind Kind, string[] Texts, char Open, char Close, bool Optional);

    private readonly Element[] elements;
    private readonly LanguageDefinition language;

    public TokenPattern(string pattern, LanguageDefinition language)
    {
        this.language = language;
        elements = [.. pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Parse)];
        if (elements.Count(e => e.Kind is Kind.Name or Kind.WordName or Kind.QualifiedName or Kind.ScopedName) > 1)
        {
            throw new LanguageDefinitionException($"{language.Name}: pattern '{pattern}' captures more than one {{name}}");
        }

        Captures = elements.Any(e => e.Kind is Kind.Name or Kind.WordName or Kind.QualifiedName or Kind.ScopedName);
    }

    /// <summary>A declaration pattern: one <c>{name}</c> for the variable and one <c>{type}</c> for its type.</summary>
    public static TokenPattern Declaration(string pattern, LanguageDefinition language)
    {
        var compiled = new TokenPattern(pattern, language);
        return compiled.Captures && compiled.elements.Count(e => e.Kind == Kind.TypeName) == 1
            ? compiled
            : throw new LanguageDefinitionException($"{language.Name}: declaration '{pattern}' needs one {{name}} and one {{type}}");
    }

    /// <summary>False for a pattern that only marks an unnamed block, such as <c>enum {</c>.</summary>
    public bool Captures { get; }

    /// <summary>Matches at <paramref name="from"/>, through to the last token when <paramref name="toEnd"/>; returns the end token and the captured name, or -1.</summary>
    public int Match(ReadOnlySpan<Token> tokens, string text, int from, bool toEnd, out NameMatch name)
    {
        name = default;
        NameMatch captured = default;
        var end = Match(tokens, text, 0, from, toEnd, ref captured);
        if (end >= 0)
        {
            name = captured;
        }

        return end;
    }

    private int Match(ReadOnlySpan<Token> tokens, string text, int element, int at, bool toEnd, ref NameMatch name)
    {
        if (element == elements.Length)
        {
            return !toEnd || at == tokens.Length ? at : -1;
        }

        var current = elements[element];
        if (current.Kind == Kind.Any)
        {
            for (var k = at; k <= tokens.Length; k++)
            {
                var end = Match(tokens, text, element + 1, k, toEnd, ref name);
                if (end >= 0)
                {
                    return end;
                }
            }

            return -1;
        }

        var saved = name;
        var next = One(tokens, text, current, at, ref name);
        if (next >= 0)
        {
            var end = Match(tokens, text, element + 1, next, toEnd, ref name);
            if (end >= 0)
            {
                return end;
            }
        }

        name = saved;
        return current.Optional ? Match(tokens, text, element + 1, at, toEnd, ref name) : -1;
    }

    private int One(ReadOnlySpan<Token> tokens, string text, Element element, int at, ref NameMatch name)
    {
        if (at >= tokens.Length)
        {
            return -1;
        }

        switch (element.Kind)
        {
            case Kind.Literal:
                var token = text.AsSpan(tokens[at].Start, tokens[at].Length);
                foreach (var literal in element.Texts)
                {
                    if (token.SequenceEqual(literal) && tokens[at].Kind is TokenKind.Identifier or TokenKind.Symbol)
                    {
                        return at + 1;
                    }
                }

                return -1;
            case Kind.Ident:
                return tokens[at].Kind == TokenKind.Identifier ? at + 1 : -1;
            case Kind.Value:
                return tokens[at].Kind is TokenKind.Number or TokenKind.StringLiteral ? at + 1 : -1;
            case Kind.Name or Kind.WordName:
                if (tokens[at].Kind != TokenKind.Identifier || (language.AnnotationMark.Length > 0 && text.AsSpan(tokens[at].Start).StartsWith(language.AnnotationMark))
                    || (element.Kind == Kind.Name && IsKeyword(tokens[at], text)))
                {
                    return -1;
                }

                // A receiver matched before keeps its type as the qualifier.
                name = name with { Start = at, End = at + 1, Name = text.Substring(tokens[at].Start, tokens[at].Length), Qualifier = name.Qualifier ?? "", Separator = name.Separator ?? "" };
                return at + 1;
            case Kind.Owner:
                return Owner(tokens, text, at, ref name);
            case Kind.QualifiedName or Kind.ScopedName or Kind.QualifiedIdent or Kind.TypeName:
                var end = Qualified(tokens, text, at, element.Kind is Kind.QualifiedName or Kind.ScopedName or Kind.TypeName, out var last);
                if (end < 0 || (element.Kind == Kind.ScopedName && last == at))
                {
                    return -1;
                }

                if (element.Kind == Kind.TypeName)
                {
                    name = name with { Type = text.Substring(tokens[last].Start, tokens[last].Length) };
                }

                // A type name takes its template arguments: AArray<BYTE, BYTE>.
                if (element.Kind is Kind.QualifiedIdent or Kind.TypeName && end < tokens.Length && Is(tokens[end], text, "<") && Group(tokens, text, end, '<', '>') is > 0 and var afterArgs)
                {
                    end = afterArgs;
                }

                if (element.Kind is Kind.QualifiedName or Kind.ScopedName)
                {
                    var separator = last > at ? Separator(tokens, text, last) : -1;
                    name = name with
                    {
                        Start = at,
                        End = end,
                        Name = SegmentName(tokens, text, last, end),
                        Qualifier = separator < 0 ? "" : Join(tokens, text, at, separator),
                        Separator = separator < 0 ? "" : text.Substring(tokens[separator].Start, tokens[separator].Length),
                    };
                }

                return end;
            case Kind.Group:
                return Group(tokens, text, at, element.Open, element.Close);
            default:
                return -1;
        }
    }

    // ( c *Cart ), ( Cart ), ( c *Cart[T] ): the last name before the type's own brackets is the owner.
    private static int Owner(ReadOnlySpan<Token> tokens, string text, int at, ref NameMatch name)
    {
        if (!Is(tokens[at], text, "(") || Group(tokens, text, at, '(', ')') is not (> 0 and var end))
        {
            return -1;
        }

        var owner = -1;
        for (var k = at + 1; k < end - 1 && !Is(tokens[k], text, "["); k++)
        {
            owner = tokens[k].Kind == TokenKind.Identifier ? k : owner;
        }

        if (owner < 0)
        {
            return -1;
        }

        name = name with { Qualifier = text.Substring(tokens[owner].Start, tokens[owner].Length), Separator = "." };
        return end;
    }

    /// <summary>Segments joined by qualifiers; <paramref name="last"/> is where the final segment starts.</summary>
    private int Qualified(ReadOnlySpan<Token> tokens, string text, int at, bool asName, out int last)
    {
        last = at;
        var i = at;
        while (true)
        {
            last = i;
            i = Segment(tokens, text, i, asName);
            if (i < 0)
            {
                return -1;
            }

            var afterArgs = i < tokens.Length && Is(tokens[i], text, "<") ? Group(tokens, text, i, '<', '>') : -1;
            var qualifierAt = afterArgs >= 0 ? afterArgs : i;
            if (qualifierAt < tokens.Length && IsQualifier(tokens[qualifierAt], text) && qualifierAt + 1 < tokens.Length)
            {
                i = qualifierAt + 1;
                continue;
            }

            return i;
        }
    }

    private int Segment(ReadOnlySpan<Token> tokens, string text, int at, bool asName)
    {
        if (at >= tokens.Length)
        {
            return -1;
        }

        if (Is(tokens[at], text, "~") && at + 1 < tokens.Length && tokens[at + 1].Kind == TokenKind.Identifier)
        {
            return at + 2;
        }

        if (tokens[at].Kind != TokenKind.Identifier)
        {
            return -1;
        }

        if (text.AsSpan(tokens[at].Start, tokens[at].Length).SequenceEqual("operator"))
        {
            var i = at + 1;
            if (i + 1 < tokens.Length && Is(tokens[i], text, "(") && Is(tokens[i + 1], text, ")"))
            {
                return i + 2;
            }

            if (i < tokens.Length && tokens[i].Kind == TokenKind.Identifier)
            {
                return i + 1;
            }

            while (i < tokens.Length && tokens[i].Kind != TokenKind.Identifier && !Is(tokens[i], text, "("))
            {
                i++;
            }

            return i > at + 1 ? i : -1;
        }

        return asName && IsKeyword(tokens[at], text) ? -1 : at + 1;
    }

    private static int Group(ReadOnlySpan<Token> tokens, string text, int at, char open, char close)
    {
        if (at >= tokens.Length || !IsChar(tokens[at], text, open))
        {
            return -1;
        }

        var depth = 0;
        for (var i = at; i < tokens.Length; i++)
        {
            if (IsChar(tokens[i], text, open))
            {
                depth++;
            }
            else if (IsChar(tokens[i], text, close))
            {
                if (--depth == 0)
                {
                    return i + 1;
                }
            }
            else if (open == '<' && tokens[i].Kind == TokenKind.Symbol && text[tokens[i].Start] is ';' or '{' or '}')
            {
                return -1;
            }
        }

        return -1;
    }

    private int Separator(ReadOnlySpan<Token> tokens, string text, int last)
    {
        var i = last - 1;
        while (i > 0 && !IsQualifier(tokens[i], text))
        {
            i--;
        }

        return i;
    }

    // ctags spelling: "~A" and "operator <<", whatever the spacing in the source.
    private static string SegmentName(ReadOnlySpan<Token> tokens, string text, int start, int end)
    {
        var first = text.AsSpan(tokens[start].Start, tokens[start].Length);
        if (first.SequenceEqual("~") && end - start == 2)
        {
            return string.Concat("~", text.AsSpan(tokens[start + 1].Start, tokens[start + 1].Length));
        }

        if (first.SequenceEqual("operator") && end - start > 1)
        {
            var symbols = new System.Text.StringBuilder("operator ");
            for (var i = start + 1; i < end; i++)
            {
                if (tokens[i].Kind == TokenKind.Identifier && i > start + 1)
                {
                    symbols.Append(' ');
                }

                symbols.Append(text, tokens[i].Start, tokens[i].Length);
            }

            return symbols.ToString();
        }

        return Join(tokens, text, start, end);
    }

    private static string Join(ReadOnlySpan<Token> tokens, string text, int start, int end) =>
        end <= start ? "" : text.Substring(tokens[start].Start, tokens[end - 1].Start + tokens[end - 1].Length - tokens[start].Start);

    private bool IsKeyword(Token token, string text) => language.IsKeyword(text.AsSpan(token.Start, token.Length));

    private bool IsQualifier(Token token, string text)
    {
        foreach (var qualifier in language.Qualifiers)
        {
            if (Is(token, text, qualifier))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Is(Token token, string text, string symbol) =>
        token.Kind == TokenKind.Symbol && text.AsSpan(token.Start, token.Length).SequenceEqual(symbol);

    private static bool IsChar(Token token, string text, char c) => token.Kind == TokenKind.Symbol && token.Length == 1 && text[token.Start] == c;

    private Element Parse(string raw)
    {
        var optional = raw.Length > 1 && raw.EndsWith('?');
        var body = optional ? raw[..^1] : raw;
        return body switch
        {
            "{name}" => new Element(Kind.Name, [], default, default, optional),
            "{name:word}" => new Element(Kind.WordName, [], default, default, optional),
            "{name:qualified}" => new Element(Kind.QualifiedName, [], default, default, optional),
            "{name:scoped}" => new Element(Kind.ScopedName, [], default, default, optional),
            "{literal}" => new Element(Kind.Value, [], default, default, optional),
            "{type}" => new Element(Kind.TypeName, [], default, default, optional),
            "{ident}" => new Element(Kind.Ident, [], default, default, optional),
            "{ident:qualified}" => new Element(Kind.QualifiedIdent, [], default, default, optional),
            "{owner}" => new Element(Kind.Owner, [], default, default, optional),
            "*" => new Element(Kind.Any, [], default, default, false),
            "(...)" => new Element(Kind.Group, [], '(', ')', optional),
            "[...]" => new Element(Kind.Group, [], '[', ']', optional),
            "{...}" => new Element(Kind.Group, [], '{', '}', optional),
            "<...>" => new Element(Kind.Group, [], '<', '>', optional),
            _ when body.StartsWith('{') && body.EndsWith('}') && body.Length > 2 =>
                throw new LanguageDefinitionException($"{language.Name}: unknown capture '{body}'"),
            _ => new Element(Kind.Literal, [.. body.Split('|').Select(a => a.Length > 1 && a[0] == '\\' ? a[1..] : a)], default, default, optional),
        };
    }
}
