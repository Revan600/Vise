namespace Vise.CodeIntel.Engine;

/// <summary>Counts parameters of a definition and arguments of a call, from the parenthesised list after a name.</summary>
public static class Arguments
{
    /// <summary>The argument range of the parameter list right after a name (past type arguments), or (-1, -1) without one.</summary>
    public static (int Min, int Max) OfDefinition(
        ReadOnlySpan<Token> tokens, string text, int afterName, IReadOnlyList<string> implicitParameters, Languages.ParameterRules rules)
    {
        var open = ListAt(tokens, text, afterName);
        if (open < 0)
        {
            return (-1, -1);
        }

        // Angle brackets pair in a parameter list: Dictionary<string, int> map is one parameter.
        var parts = Parts(tokens, text, open, angles: true, out _);
        var min = 0;
        var max = 0;
        for (var p = 0; p < parts.Count; p++)
        {
            var part = tokens[parts[p].Start..parts[p].End];
            if (part.Length == 0 || (parts.Count == 1 && part.Length == 1 && Is(part[0], text, "void")))
            {
                continue;
            }

            if (p == 0 && Implicit(part, text, implicitParameters))
            {
                continue;
            }

            if (part.Length == 1 && Any(part, text, rules.Markers))
            {
                continue;
            }

            if (Any(part, text, rules.Variadic) || (part.Length > 1 && Any(part[..1], text, rules.VariadicFirst)))
            {
                return (min, int.MaxValue);
            }

            max++;
            if (!AtDepthZero(part, text, "="))
            {
                min++;
            }
        }

        return (min, max);
    }

    /// <summary>The number of arguments when the name at <paramref name="name"/> is called, or null when it is not.</summary>
    public static int? OfCall(ReadOnlySpan<Token> tokens, string text, int name)
    {
        var open = ListAt(tokens, text, name + 1);
        if (open < 0)
        {
            return null;
        }

        // In a call < and > compare: f(a < b, c) passes two.
        var parts = Parts(tokens, text, open, angles: false, out _);
        return parts.Count(p => p.End > p.Start);
    }

    // The "(" at `at`, or after one balanced <...> or [...] of type arguments.
    private static int ListAt(ReadOnlySpan<Token> tokens, string text, int at)
    {
        if (at < tokens.Length && (Is(tokens[at], text, "<") || Is(tokens[at], text, "[")))
        {
            var close = Is(tokens[at], text, "<") ? ">" : "]";
            var depth = 0;
            for (var i = at; i < tokens.Length; i++)
            {
                depth += Is(tokens[i], text, Is(tokens[at], text, "<") ? "<" : "[") ? 1 : Is(tokens[i], text, close) ? -1 : 0;
                if (depth == 0)
                {
                    at = i + 1;
                    break;
                }
            }
        }

        return at < tokens.Length && Is(tokens[at], text, "(") ? at : -1;
    }

    private static List<(int Start, int End)> Parts(ReadOnlySpan<Token> tokens, string text, int open, bool angles, out int close)
    {
        var parts = new List<(int, int)>();
        var depth = 0;
        var start = open + 1;
        close = tokens.Length;
        for (var i = open; i < tokens.Length; i++)
        {
            var t = tokens[i];
            if (t.Kind == TokenKind.Symbol && t.Length == 1)
            {
                switch (text[t.Start])
                {
                    case '(' or '[' or '{':
                    case '<' when angles:
                        depth++;
                        break;
                    case ')' or ']' or '}':
                    case '>' when angles && depth > 1:
                        depth--;
                        break;
                    case ',' when depth == 1:
                        parts.Add((start, i));
                        start = i + 1;
                        break;
                }
            }

            if (depth == 0)
            {
                close = i;
                parts.Add((start, i));
                break;
            }
        }

        return parts;
    }

    private static bool Implicit(ReadOnlySpan<Token> part, string text, IReadOnlyList<string> names)
    {
        foreach (var token in part)
        {
            if (token.Kind == TokenKind.Identifier && !Is(token, text, "mut"))
            {
                return names.Any(n => Is(token, text, n));
            }
        }

        return false;
    }

    private static bool AtDepthZero(ReadOnlySpan<Token> part, string text, string symbol)
    {
        var depth = 0;
        foreach (var token in part)
        {
            if (token.Kind == TokenKind.Symbol && token.Length == 1)
            {
                depth += text[token.Start] is '(' or '[' or '{' or '<' ? 1 : text[token.Start] is ')' or ']' or '}' or '>' ? -1 : 0;
            }

            if (depth == 0 && Is(token, text, symbol))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Any(ReadOnlySpan<Token> part, string text, IReadOnlyList<string> words)
    {
        foreach (var token in part)
        {
            foreach (var word in words)
            {
                if (Is(token, text, word))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Is(Token token, string text, string word) => text.AsSpan(token.Start, token.Length).SequenceEqual(word);
}
