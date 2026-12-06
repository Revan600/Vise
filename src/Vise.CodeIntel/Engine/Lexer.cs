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

        if (char.IsAsciiDigit(c) || (c == '.' && s.Position + 1 < text.Length && char.IsAsciiDigit(text[s.Position + 1])))
        {
            var end = s.Position + 1;
            while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or '.' or '\''
                || (text[end] is '+' or '-' && text[end - 1] is 'e' or 'E' or 'p' or 'P')))
            {
                end++;
            }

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
            if (!rest.StartsWith(open))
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
        var text = s.Text;
        var start = s.Position;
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

            var token = s.Make(TokenKind.StringLiteral, start, 0);
            var end = rule.Raw switch
            {
                "cpp" => RawCpp(ref s, open + rule.Open.Length),
                "quotes" => RawQuotes(ref s, open),
                _ => Delimited(ref s, open + rule.Open.Length, rule),
            };
            s.Tokens.Add(token with { Length = end - start });
            s.Position = end;
            return true;
        }

        return false;
    }

    private static int Delimited(ref State s, int i, StringRule rule)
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

            if (rule.Escape == c && i + 1 < text.Length)
            {
                i = text[i + 1] == '\n' ? Advance(ref s, i + 1) : i + 2;
                continue;
            }

            if (rule.Interpolation is var (holeOpen, holeClose))
            {
                if (text.AsSpan(i).StartsWith(holeOpen) && !(holes == 0 && text.AsSpan(i + holeOpen.Length).StartsWith(holeOpen)))
                {
                    holes++;
                    i += holeOpen.Length;
                    continue;
                }

                if (holes > 0 && text.AsSpan(i).StartsWith(holeClose))
                {
                    holes--;
                    i += holeClose.Length;
                    continue;
                }

                if (holes == 0 && text.AsSpan(i).StartsWith(holeOpen + holeOpen))
                {
                    i += 2 * holeOpen.Length;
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
