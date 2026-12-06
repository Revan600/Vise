using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Engine;

/// <param name="Start">First token, in <see cref="FileStructure.Code"/> or, for a directive, <see cref="FileStructure.Directives"/>.</param>
/// <param name="End">One past the last token.</param>
/// <param name="Parent">The statement whose block holds this one; -1 at the top level.</param>
/// <param name="Opens">The statement opens a block: its header ends where the block starts.</param>
/// <param name="EndLine">The last line of the statement, or of its block when it opens one.</param>
/// <param name="Follows">The statement whose block closed right before this one started; -1 otherwise.</param>
public readonly record struct Statement(int Start, int End, int Parent, bool Opens, bool IsDirective, int EndLine, int Follows = -1);

/// <summary>A file's tokens cut into statements and nested blocks, by the language's block style.</summary>
public sealed class FileStructure
{
    private readonly string text;
    private readonly LanguageDefinition language;
    private readonly List<Statement> statements = [];
    private readonly List<Token> code = [];
    private readonly List<Token> directives = [];
    private List<int> stack = [];
    private int closedBlock = -1;
    private int pendingBoundary = -1;
    private bool statementValues;

    // Conditional branches: the blocks open at the start of each conditional, and after its first branch.
    private readonly Stack<(List<int> AtStart, List<int>? AfterFirst)> conditionals = new();

    private FileStructure(string text, LanguageDefinition language)
    {
        this.text = text;
        this.language = language;
    }

    public IReadOnlyList<Statement> Statements => statements;

    /// <summary>The tokens outside preprocessor directives.</summary>
    public IReadOnlyList<Token> Code => code;

    public ReadOnlySpan<Token> CodeSpan => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(code);

    public IReadOnlyList<Token> Directives => directives;

    public string Text => text;

    public ReadOnlySpan<Token> TokensOf(Statement statement) =>
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(statement.IsDirective ? directives : code)[statement.Start..statement.End];

    public static FileStructure Build(string text, IReadOnlyList<Token> tokens, LanguageDefinition language)
    {
        var structure = new FileStructure(text, language);
        structure.Split(tokens);
        return structure;
    }

    private void Split(IReadOnlyList<Token> tokens)
    {
        var start = 0;
        var brackets = 0;
        var expressionBraces = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.Directive)
            {
                i = Directive(tokens, i);
                continue;
            }

            if (token.Kind == TokenKind.Newline && language.Blocks == BlockStyle.Braces)
            {
                pendingBoundary = code.Count > start ? code.Count : -1;
                continue;
            }

            code.Add(token);
            var j = code.Count - 1;
            switch (language.Blocks)
            {
                case BlockStyle.Braces:
                    Braces(token, j, ref start, ref brackets, ref expressionBraces);
                    break;
                case BlockStyle.Indent:
                    if (token.Kind == TokenKind.Newline)
                    {
                        Indented(start, j);
                        start = j + 1;
                    }

                    break;
                case BlockStyle.Keywords:
                    if (token.Kind == TokenKind.Newline || (Is(token, ";") && brackets == 0))
                    {
                        Keyworded(start, j);
                        start = j + 1;
                    }

                    brackets += Is(token, "(") || Is(token, "[") ? 1 : (Is(token, ")") || Is(token, "]")) && brackets > 0 ? -1 : 0;
                    break;
            }
        }

        var last = code.Count > 0 ? code[^1].Line : 1;
        switch (language.Blocks)
        {
            case BlockStyle.Braces:
                Add(start, code.Count, opens: false);
                break;
            case BlockStyle.Indent:
                Indented(start, code.Count);
                break;
            case BlockStyle.Keywords:
                Keyworded(start, code.Count);
                break;
        }

        while (stack.Count > 0)
        {
            Close(last);
        }
    }

    private void Braces(Token token, int j, ref int start, ref int brackets, ref int expressionBraces)
    {
        if (pendingBoundary >= 0)
        {
            var rules = language.Newlines!;
            if (brackets == 0 && expressionBraces == 0 && !IsAny(code[pendingBoundary - 1], rules.ContinueAfter) && !IsAny(token, rules.ContinueBefore))
            {
                Add(start, pendingBoundary, opens: false);
                start = pendingBoundary;
            }

            pendingBoundary = -1;
        }

        if (brackets == 0 && expressionBraces == 0 && IsAny(token, language.ValueBracesInStatementAfter))
        {
            statementValues = true;
        }
        if (token.Kind != TokenKind.Symbol || token.Length != 1)
        {
            return;
        }

        switch (text[token.Start])
        {
            case '(' or '[':
                brackets++;
                break;
            case ')' or ']':
                brackets = Math.Max(0, brackets - 1);
                break;
            case '{' when brackets > 0 || expressionBraces > 0 || statementValues || (j > 0 && IsAny(code[j - 1], language.ValueBracesAfter)):
                expressionBraces++;
                break;
            case '{':
                Add(start, j, opens: true);
                start = j + 1;
                break;
            case '}' when expressionBraces > 0:
                expressionBraces--;
                break;
            case '}':
                Add(start, j, opens: false);
                if (stack.Count > 0)
                {
                    closedBlock = stack[^1];
                    Close(token.Line);
                }

                start = j + 1;
                break;
            case ':' when j == start + 1 && brackets == 0 && expressionBraces == 0 && IsAny(code[start], language.Labels):
                Add(start, j + 1, opens: false);
                start = j + 1;
                break;
            case ';' when brackets == 0 && expressionBraces == 0:
                Add(start, j, opens: false);
                start = j + 1;
                closedBlock = -1;
                break;
        }
    }

    private void Indented(int start, int end)
    {
        if (start >= end)
        {
            return;
        }

        var column = code[start].Column;
        while (stack.Count > 0 && code[statements[stack[^1]].Start].Column >= column)
        {
            Close(code[start - 1 >= 0 ? start - 1 : 0].Line);
        }

        Add(start, end, opens: Is(code[end - 1], ":"));
    }

    private void Keyworded(int start, int end)
    {
        var opens = 0;
        for (var k = start; k < end; k++)
        {
            var word = Word(code[k]);
            if (word.Length == 0 || NotAKeyword(k))
            {
                continue;
            }

            if (language.BlockClosers.Contains(word))
            {
                opens--;
            }
            else if (k == start && language.BlockOpeners.Contains(word))
            {
                opens += language.EndlessOpeners.Contains(word) && Endless(k, end) ? 0 : 1;
            }
            else if (language.BlockOpenersAnywhere.Contains(word) || (language.BlockOpeners.Contains(word) && k > start && IsAny(code[k - 1], ValueStarts)))
            {
                // x = if ok then 1 else 2 end: an opener where a value starts opens too; one after a value is a modifier (x = 1 if ok).
                opens++;
            }
        }

        var line = end > start ? code[end - 1].Line : 0;
        for (; opens < 0 && stack.Count > 0; opens++)
        {
            Close(line);
        }

        Add(start, end, opens: opens > 0);
        for (var extra = 1; extra < opens; extra++)
        {
            stack.Add(statements.Count - 1);
        }
    }

    // Where a value starts: after an assignment or an opening bracket or a comma.
    private static readonly string[] ValueStarts = ["=", "(", "[", ",", "<<", "||=", "&&=", "+=", "-=", "*=", "/=", "=>"];

    // A method called end (range.end), a symbol (:end) or a hash key (end: 1) is no block word.
    private bool NotAKeyword(int k) =>
        (k > 0 && code[k - 1].Kind == TokenKind.Symbol && (IsAny(code[k - 1], Members) || (Is(code[k - 1], ":") && code[k - 1].Start + 1 == code[k].Start)))
        || (k + 1 < code.Count && Is(code[k + 1], ":") && code[k].Start + code[k].Length == code[k + 1].Start);

    private static readonly string[] Members = [".", "&.", "::"];

    // def twice(x) = x * 2: the name, its parameters, then "=". A setter (def name=(v)) is no such one.
    private bool Endless(int k, int end)
    {
        var j = k + 1;
        j += j < end && code[j].Kind == TokenKind.Identifier ? 1 : j < end ? 1 : 0;
        while (j + 1 < end && Is(code[j], ".") && code[j + 1].Kind == TokenKind.Identifier)
        {
            j += 2;
        }

        if (j + 1 < end && Is(code[j], "=") && code[j - 1].Start + code[j - 1].Length == code[j].Start && Is(code[j + 1], "("))
        {
            return false;
        }

        if (j < end && Is(code[j], "("))
        {
            for (var depth = 0; j < end; j++)
            {
                depth += Is(code[j], "(") ? 1 : Is(code[j], ")") ? -1 : 0;
                if (depth == 0)
                {
                    j++;
                    break;
                }
            }
        }

        return j < end && Is(code[j], "=");
    }

    private int Directive(IReadOnlyList<Token> tokens, int i)
    {
        var start = directives.Count;
        for (i++; i < tokens.Count && tokens[i].Kind != TokenKind.DirectiveEnd; i++)
        {
            directives.Add(tokens[i]);
        }

        if (directives.Count > start)
        {
            statements.Add(new Statement(start, directives.Count, Parent(), false, true, directives[^1].Line));
            Conditional(Word(directives[start]));
        }

        return i;
    }

    private void Conditional(string directive)
    {
        if (language.Conditionals is not { } rules)
        {
            return;
        }

        if (rules.Start.Contains(directive))
        {
            conditionals.Push(([.. stack], null));
        }
        else if (rules.Alternative.Contains(directive) && conditionals.Count > 0)
        {
            var (atStart, afterFirst) = conditionals.Pop();
            conditionals.Push((atStart, afterFirst ?? [.. stack]));
            stack = [.. atStart];
        }
        else if (rules.End.Contains(directive) && conditionals.Count > 0)
        {
            var (_, afterFirst) = conditionals.Pop();
            if (afterFirst is not null)
            {
                stack = afterFirst;
            }
        }
    }

    private void Add(int start, int end, bool opens)
    {
        if (start >= end && !opens)
        {
            statementValues = false;
            return;
        }

        var line = end > start ? code[end - 1].Line : code[Math.Min(end, code.Count - 1)].Line;
        statements.Add(new Statement(start, end, Parent(), opens, false, line, closedBlock));
        closedBlock = -1;
        statementValues = false;
        if (opens)
        {
            stack.Add(statements.Count - 1);
        }
    }

    private void Close(int line)
    {
        var opener = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        statements[opener] = statements[opener] with { EndLine = Math.Max(line, statements[opener].EndLine) };
    }

    private int Parent() => stack.Count > 0 ? stack[^1] : -1;

    private bool IsAny(Token token, IReadOnlyList<string> words)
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

    private bool Is(Token token, string symbol) => token.Kind == TokenKind.Symbol && text.AsSpan(token.Start, token.Length).SequenceEqual(symbol);

    private string Word(Token token) => token.Kind == TokenKind.Identifier ? text.Substring(token.Start, token.Length) : "";
}
