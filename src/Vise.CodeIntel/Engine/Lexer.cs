using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Engine;

public enum TokenKind : byte
{
    Identifier,
    Number,
    StringLiteral,
    Symbol,

    /// <summary>The preprocessor mark that starts a directive line; the directive's tokens follow up to <see cref="DirectiveEnd"/>.</summary>
    Directive,
    DirectiveEnd,

    /// <summary>End of a logical line, for languages whose line ends can end statements.</summary>
    Newline,
}

/// <param name="Column">Indentation-aware column of the first character, tabs to the next multiple of 8.</param>
public readonly record struct Token(TokenKind Kind, int Start, int Length, int Line, int Column);

/// <summary>One linear pass by the language's table; unfinished code never stops it.</summary>
public sealed class Lexer(LanguageDefinition language)
{
    private const int TabWidth = 8;

    public List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>(text.Length / 5 + 16);
        var state = new State(text, tokens);
        while (state.Position < text.Length)
        {
            Step(ref state);
        }

        if (state.InDirective)
        {
            state.Emit(TokenKind.DirectiveEnd, text.Length, 0);
        }

        return tokens;
    }

    private void Step(ref State s)
    {
        var text = s.Text;
        var c = text[s.Position];
        if (c == '\n')
        {
            EndLine(ref s);
            return;
        }

        if (c == '\\' && NextLineBreak(text, s.Position + 1) is var skip and > 0)
        {
            s.Position += 1 + skip;
            s.NewLine();
            s.AtLineStart = false;
            return;
        }

        if (char.IsWhiteSpace(c))
        {
            s.Position++;
            return;
        }

        if (SkipComment(ref s))
        {
            return;
        }

        if (s.AtLineStart && language.Preprocessor is { } mark && text.AsSpan(s.Position).StartsWith(mark))
        {
            s.Emit(TokenKind.Directive, s.Position, mark.Length);
            s.InDirective = true;
            s.Position += mark.Length;
            return;
        }

        s.AtLineStart = false;
        if (TryString(ref s))
        {
            return;
        }

        if (IsIdentifierStart(c))
        {
            var end = s.Position + 1;
            while (end < text.Length && IsIdentifierPart(text[end]))
            {
                end++;
            }

            s.Emit(TokenKind.Identifier, s.Position, end - s.Position);
            s.Position = end;
            return;
        }

        // ".5" is a number; "x.0" (a tuple field) is a member access.
        if (char.IsAsciiDigit(c) || (c == '.' && s.Position + 1 < text.Length && char.IsAsciiDigit(text[s.Position + 1]) && !AfterOperand(s)))
        {
            var end = NumberEnd(text, s.Position);
            s.Emit(TokenKind.Number, s.Position, end - s.Position);
            s.Position = end;
            return;
        }

        var length = 1;
        foreach (var op in language.Operators)
        {
            if (text.AsSpan(s.Position).StartsWith(op))
            {
                length = op.Length;
                break;
            }
        }

        // Line ends inside brackets never end a statement; in brace languages a brace is a block, so it does not count.
        if (length == 1 && (c is '(' or '[' or ')' or ']' || language.Blocks != BlockStyle.Braces))
        {
            s.Depth += c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' && s.Depth > 0 ? -1 : 0;
        }

        s.Emit(TokenKind.Symbol, s.Position, length);
        s.Position += length;
    }

    // Digits, letters of suffixes and hex, separators; a dot only before a digit or as the last thing of the number
    // ("1." but not "0..len" or "5.times"); a sign only in an exponent followed by a digit ("1e-5", not "0x1e-x").
    private static int NumberEnd(string text, int start)
    {
        var hex = text[start] == '0' && start + 1 < text.Length && text[start + 1] is 'x' or 'X';
        var dotted = text[start] == '.';
        var end = start + 1;
        while (end < text.Length)
        {
            var ch = text[end];
            var next = end + 1 < text.Length ? text[end + 1] : '\0';
            if (char.IsAsciiLetterOrDigit(ch) || ch == '_' || (ch == '\'' && char.IsAsciiHexDigit(next)))
            {
                end++;
            }
            else if (ch == '.' && !dotted && !hex && (char.IsAsciiDigit(next) || !(char.IsLetter(next) || next is '_' or '.')))
            {
                dotted = true;
                end++;
            }
            else if (ch is '+' or '-' && char.IsAsciiDigit(next) && (hex ? text[end - 1] is 'p' or 'P' : text[end - 1] is 'e' or 'E'))
            {
                end++;
            }
            else
            {
                break;
            }
        }

        return end;
    }

    // The previous token ends an operand: what follows is an operator, a member access or a division, not a new value.
    private static bool AfterOperand(State s) =>
        s.Tokens.Count > 0 && s.Tokens[^1] is var last
        && (last.Kind is TokenKind.Identifier or TokenKind.Number or TokenKind.StringLiteral
            || (last.Kind == TokenKind.Symbol && last.Length == 1 && s.Text[last.Start] is ')' or ']'));

    private void EndLine(ref State s)
    {
        if (s.InDirective)
        {
            s.Emit(TokenKind.DirectiveEnd, s.Position, 0);
            s.InDirective = false;
        }
        else if ((language.Blocks != BlockStyle.Braces || language.Newlines is not null)
            && s.Depth == 0 && s.Tokens.Count > 0 && s.Tokens[^1].Kind != TokenKind.Newline)
        {
            s.Emit(TokenKind.Newline, s.Position, 0);
        }

        s.Position++;
        s.NewLine();
    }

    private bool SkipComment(ref State s)
    {
        var rest = s.Text.AsSpan(s.Position);
        foreach (var (open, close) in language.BlockComments)
        {
            if (!rest.StartsWith(open) || (language.BlockCommentsAtLineStart && !s.AtLineStart))
            {
                continue;
            }

            var depth = 1;
            var i = s.Position + open.Length;
            while (i < s.Text.Length && depth > 0)
            {
                if (s.Text.AsSpan(i).StartsWith(close))
                {
                    depth--;
                    i += close.Length;
                }
                else if (language.NestedComments && s.Text.AsSpan(i).StartsWith(open))
                {
                    depth++;
                    i += open.Length;
                }
                else
                {
                    i = Advance(ref s, i);
                }
            }

            s.Position = i;
            return true;
        }

        foreach (var line in language.LineComments)
        {
            if (rest.StartsWith(line))
            {
                var end = s.Text.IndexOf('\n', s.Position);
                s.Position = end < 0 ? s.Text.Length : end;
                return true;
            }
        }

        return false;
    }

    /// <summary>A string at the current position: one of a rule's prefixes (<c>""</c> for none) and its opening delimiter.</summary>
    private bool TryString(ref State s)
    {
        var start = s.Position;
        var token = s.Make(TokenKind.StringLiteral, start, 0);
        var line = (s.Line, s.LineStart, s.AtLineStart);
        if (StringEnd(ref s, start, s.Tokens.Count > 0 ? s.Tokens[^1] : null) is not (> 0 and var end))
        {
            (s.Line, s.LineStart, s.AtLineStart) = line;
            return false;
        }

        s.Tokens.Add(token with { Length = end - start });
        s.Position = end;
        return true;
    }

    /// <summary>Where the string starting at <paramref name="start"/> ends, or -1 when none starts there (a rule may decline: a lifetime is no character).</summary>
    /// <param name="nested">Inside an interpolation hole, where a slash is always division.</param>
    private int StringEnd(ref State s, int start, Token? previous, bool nested = false)
    {
        var text = s.Text;
        foreach (var rule in language.Strings)
        {
            var open = -1;
            foreach (var prefix in rule.Prefixes)
            {
                if (text.AsSpan(start).StartsWith(prefix) && text.AsSpan(start + prefix.Length).StartsWith(rule.Open))
                {
                    open = start + prefix.Length;
                    break;
                }
            }

            if (open < 0)
            {
                continue;
            }

            var end = rule.Raw switch
            {
                "cpp" => RawCpp(ref s, open + rule.Open.Length),
                "quotes" => RawQuotes(ref s, open),
                "triple" => Triple(ref s, open + rule.Open.Length),
                "char" => CharLiteral(text, open),
                "hashes" => Hashes(ref s, open),
                "regex" => nested ? -1 : RegexLiteral(s, open, previous),
                _ => Delimited(ref s, open + rule.Open.Length, rule),
            };
            if (end > 0)
            {
                return end;
            }
        }

        return -1;
    }

    private int Delimited(ref State s, int i, StringRule rule)
    {
        var text = s.Text;
        var holes = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (holes == 0 && text.AsSpan(i).StartsWith(rule.Close))
            {
                if (rule.Doubled && text.AsSpan(i + rule.Close.Length).StartsWith(rule.Close))
                {
                    i += 2 * rule.Close.Length;
                    continue;
                }

                return i + rule.Close.Length;
            }

            if (holes == 0 && rule.Escape == c && i + 1 < text.Length)
            {
                i = text[i + 1] == '\n' ? Advance(ref s, i + 1) : i + 2;
                continue;
            }

            if (rule.Interpolation is var (holeOpen, holeClose))
            {
                if (holes > 0)
                {
                    // Inside a hole is code: its strings and braces end inside it.
                    if (text.AsSpan(i).StartsWith(holeClose))
                    {
                        holes--;
                        i += holeClose.Length;
                        continue;
                    }

                    if (StringEnd(ref s, i, null, nested: true) is > 0 and var nested)
                    {
                        i = nested;
                        continue;
                    }

                    if (text.AsSpan(i).StartsWith(holeOpen) || (holeClose == "}" && c == '{'))
                    {
                        holes++;
                        i += text.AsSpan(i).StartsWith(holeOpen) ? holeOpen.Length : 1;
                        continue;
                    }
                }
                else if (text.AsSpan(i).StartsWith(holeOpen + holeOpen))
                {
                    i += 2 * holeOpen.Length;
                    continue;
                }
                else if (text.AsSpan(i).StartsWith(holeOpen))
                {
                    holes++;
                    i += holeOpen.Length;
                    continue;
                }
            }

            if (c == '\n' && !rule.Multiline && holes == 0)
            {
                return i;
            }

            i = Advance(ref s, i);
        }

        return i;
    }

    // Three quotes open; a run of three or more closes, all of it (Kotlin: """a"""" is a" ).
    private static int Triple(ref State s, int i)
    {
        while (i < s.Text.Length)
        {
            if (s.Text.AsSpan(i).StartsWith("\"\"\""))
            {
                while (i < s.Text.Length && s.Text[i] == '"')
                {
                    i++;
                }

                return i;
            }

            i = Advance(ref s, i);
        }

        return i;
    }

    // 'x', '\n', '\u{1F600}', a surrogate pair; anything else after a quote ('a in a lifetime) is no character.
    private static int CharLiteral(string text, int open)
    {
        var i = open + 1;
        if (i >= text.Length || text[i] == '\n')
        {
            return -1;
        }

        if (text[i] == '\\')
        {
            for (var k = i + 2; k < Math.Min(text.Length, i + 14); k++)
            {
                if (text[k] == '\'')
                {
                    return k + 1;
                }
            }

            return -1;
        }

        var width = char.IsHighSurrogate(text[i]) ? 2 : 1;
        return i + width < text.Length && text[i + width] == '\'' ? i + width + 1 : -1;
    }

    // r#"..."#, r##"..."##: the quote closes with as many hashes as opened; r#type is a raw name, no string.
    private static int Hashes(ref State s, int open)
    {
        var i = open;
        while (i < s.Text.Length && s.Text[i] == '#')
        {
            i++;
        }

        return i < s.Text.Length && s.Text[i] == '"' ? Until(ref s, i + 1, "\"" + new string('#', i - open)) : -1;
    }

    // A slash starts a pattern where a value can start (after an operator, a keyword or at the start), not after an operand.
    private int RegexLiteral(State s, int open, Token? previous)
    {
        var text = s.Text;
        if (previous is { } last && (AfterOperand(s) && !(last.Kind == TokenKind.Identifier && language.IsKeyword(text.AsSpan(last.Start, last.Length)))
            || (last.Kind == TokenKind.Symbol && text[last.Start] == '}')))
        {
            return -1;
        }

        var inClass = false;
        for (var i = open + 1; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\n':
                    return -1;
                case '\\':
                    i++;
                    break;
                case '[':
                    inClass = true;
                    break;
                case ']':
                    inClass = false;
                    break;
                case '/' when !inClass:
                    var end = i + 1;
                    while (end < text.Length && char.IsAsciiLetter(text[end]))
                    {
                        end++;
                    }

                    return end;
            }
        }

        return -1;
    }

    // R"tag( ... )tag"
    private static int RawCpp(ref State s, int i)
    {
        var paren = s.Text.IndexOf('(', i);
        if (paren < 0 || paren - i > 16)
        {
            return i;
        }

        var close = ")" + s.Text[i..paren] + "\"";
        return Until(ref s, paren + 1, close);
    }

    // A run of N >= 3 quotes closed by a run of N.
    private static int RawQuotes(ref State s, int i)
    {
        var quote = s.Text[i];
        var run = 0;
        while (i + run < s.Text.Length && s.Text[i + run] == quote)
        {
            run++;
        }

        return Until(ref s, i + run, new string(quote, run));
    }

    private static int Until(ref State s, int i, string close)
    {
        while (i < s.Text.Length)
        {
            if (s.Text.AsSpan(i).StartsWith(close))
            {
                return i + close.Length;
            }

            i = Advance(ref s, i);
        }

        return i;
    }

    // Moves past one character, counting lines.
    private static int Advance(ref State s, int i)
    {
        if (s.Text[i] == '\n')
        {
            s.Position = i + 1;
            s.NewLine();
        }

        return i + 1;
    }

    private static int NextLineBreak(string text, int i) =>
        i < text.Length && text[i] == '\n' ? 1 : i + 1 < text.Length && text[i] == '\r' && text[i + 1] == '\n' ? 2 : 0;

    private bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_' || language.IdentifierStart.Contains(c, StringComparison.Ordinal);

    private bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_' || language.IdentifierPart.Contains(c, StringComparison.Ordinal);

    private struct State(string text, List<Token> tokens)
    {
        public readonly string Text = text;
        public readonly List<Token> Tokens = tokens;
        public int Position;
        public int Line = 1;
        public int LineStart;
        public bool AtLineStart = true;
        public bool InDirective;
        public int Depth;

        public void NewLine()
        {
            Line++;
            LineStart = Position;
            AtLineStart = true;
        }

        public readonly void Emit(TokenKind kind, int start, int length) => Tokens.Add(Make(kind, start, length));

        public readonly Token Make(TokenKind kind, int start, int length) => new(kind, start, length, Line, Column(start));

        private readonly int Column(int start)
        {
            var column = 0;
            for (var i = LineStart; i < start && i < Text.Length; i++)
            {
                column = Text[i] == '\t' ? (column / TabWidth + 1) * TabWidth : column + 1;
            }

            return column;
        }
    }
}
