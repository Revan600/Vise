namespace Vise.CodeIntel.Languages;

public enum BlockStyle
{
    /// <summary><c>{ }</c> open and close blocks.</summary>
    Braces,

    /// <summary>A header ending with <c>:</c> and deeper indented lines (Python).</summary>
    Indent,

    /// <summary>Keyword pairs such as <c>do</c> ... <c>end</c> (Ruby, Lua).</summary>
    Keywords,
}

/// <summary>Whether a definition has a body block.</summary>
public enum BodyRule
{
    Any,
    Required,
    None,
}

/// <summary>Where in a statement a definition pattern may match.</summary>
public enum Anchor
{
    Start,
    End,
    Any,

    /// <summary>The pattern covers the statement (or part) from its first token to its last.</summary>
    Whole,
}

/// <param name="Escape">The escape character, or null when the string has none.</param>
/// <param name="Doubled">A doubled closing delimiter stands for itself (<c>""</c> in a verbatim string).</param>
/// <param name="Prefixes">What may stand right before the opening delimiter (<c>r</c>, <c>u8</c>, <c>$@</c>); <c>""</c> for nothing.</param>
/// <param name="Raw"><c>cpp</c> for <c>R"tag( ... )tag"</c>; <c>quotes</c> for a run of three or more quotes closed by the same run.</param>
/// <param name="Interpolation">Delimiters of code holes inside the string, such as <c>{</c> and <c>}</c>.</param>
public sealed record StringRule(
    string Open,
    string Close,
    char? Escape,
    bool Doubled,
    IReadOnlyList<string> Prefixes,
    bool Multiline,
    string? Raw,
    (string Open, string Close)? Interpolation);

/// <param name="Pattern">Tokens to match; see <see cref="Engine.TokenPattern"/>.</param>
/// <param name="Scope">The definition's body names a scope: definitions inside it get its name as a qualifier.</param>
/// <param name="Inside">
/// Kinds of the enclosing definition it may appear in, <c>file</c> for the top level; a block no definition opened takes
/// the kind of its own enclosing one. Empty for anywhere.
/// </param>
/// <param name="Exclude">Tokens that rule a match out when they stand outside brackets before the name, such as <c>=</c>.</param>
/// <param name="Split">Splits the statement at this token outside brackets and matches every part (<c>,</c> for enumerators).</param>
/// <param name="Directive">The rule reads preprocessor directives (<c>define {name}</c>) instead of code.</param>
/// <param name="After">
/// A pattern for the start of the statement whose block closed right before this one: the rule reads what follows a
/// block, such as the names after <c>typedef struct { ... }</c>. Null for ordinary statements.
/// </param>
/// <param name="Cut">Each part ends before the first of these outside brackets: <c>=</c> drops an initialiser.</param>
/// <param name="Group">A word that opens a parenthesised group of declarations, one a line (Go's <c>const ( A = 1 \n B = 2 )</c>): the pattern applies to each line.</param>
public sealed record DefinitionRule(
    string Kind, string Pattern, bool Scope, BodyRule Body, IReadOnlyList<string> Inside, Anchor Anchor, IReadOnlyList<string> Exclude, string? Split,
    bool Directive, string? After, IReadOnlyList<string> Cut, string? Group = null);

/// <summary>
/// For brace languages without semicolons (Go, Kotlin, JavaScript): a line end outside brackets ends a statement, unless
/// the line ends with a token of <paramref name="ContinueAfter"/> or the next starts with one of <paramref name="ContinueBefore"/>.
/// </summary>
public sealed record NewlineRules(IReadOnlyList<string> ContinueAfter, IReadOnlyList<string> ContinueBefore);

/// <summary>How a parameter list reads.</summary>
/// <param name="Variadic">A token anywhere in a parameter that takes any number of arguments (<c>...</c>, <c>params</c>, <c>vararg</c>).</param>
/// <param name="VariadicFirst">A token that, starting a parameter with a name after it, takes any number (<c>*args</c>, <c>**kwargs</c>).</param>
/// <param name="Markers">A parameter of only this token is no parameter (Python's <c>*</c> and <c>/</c>).</param>
/// <param name="NamedArgument">The symbol of a named argument in a call (<c>f(x=1)</c>), which is no write of <c>x</c>; null where it is an assignment.</param>
public sealed record ParameterRules(IReadOnlyList<string> Variadic, IReadOnlyList<string> VariadicFirst, IReadOnlyList<string> Markers, string? NamedArgument)
{
    public static readonly ParameterRules Default = new(["..."], [], [], null);
}

/// <summary>How an outline shows a definition: its signature and the first sentence of its doc comment.</summary>
/// <param name="Cut">The signature ends before the first of these outside brackets after the name: <c>=</c> drops a value, <c>=&gt;</c> a body.</param>
/// <param name="Attributes">What starts an attribute or annotation (<c>[</c>, <c>#[</c>, <c>@</c>): left out of the signature, and skipped between a doc comment and its definition.</param>
/// <param name="Markup"><c>xml</c>: the doc comment is XML (its <c>summary</c> element, tags dropped); null for plain text.</param>
/// <param name="Docstring">A string that starts a definition's body documents it (Python).</param>
public sealed record OutlineRules(IReadOnlyList<string> Cut, IReadOnlyList<string> Attributes, string? Markup, bool Docstring)
{
    public static readonly OutlineRules None = new([], [], null, false);
}

/// <summary>Preprocessor directives that start, switch and end conditional branches; only the first branch shapes blocks.</summary>
public sealed record Conditionals(IReadOnlyList<string> Start, IReadOnlyList<string> Alternative, IReadOnlyList<string> End);

/// <summary>Everything Vise knows about a language; nothing about languages lives in code.</summary>
public sealed record LanguageDefinition
{
    public required string Name { get; init; }

    /// <summary>File name patterns: <c>*.ext</c> or a whole file name.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    public IReadOnlyList<string> LineComments { get; init; } = [];

    public IReadOnlyList<(string Open, string Close)> BlockComments { get; init; } = [];

    public bool NestedComments { get; init; }

    /// <summary>Block comments open only at the start of a line (Ruby's <c>=begin</c>).</summary>
    public bool BlockCommentsAtLineStart { get; init; }

    /// <summary>A word starting with this is an annotation (<c>@Override</c>), never a defined name; empty where such a word is a name.</summary>
    public string AnnotationMark { get; init; } = "";

    /// <summary>For <see cref="BlockStyle.Keywords"/>: openers whose header followed by <c>=</c> has no block (<c>def twice(x) = x * 2</c>).</summary>
    public IReadOnlyList<string> EndlessOpeners { get; init; } = [];

    public IReadOnlyList<StringRule> Strings { get; init; } = [];

    /// <summary>Multi-character operators, matched longest first; any other symbol is one character.</summary>
    public IReadOnlyList<string> Operators { get; init; } = [];

    /// <summary>Characters besides letters and <c>_</c> that may start an identifier, and that may continue one.</summary>
    public string IdentifierStart { get; init; } = "";

    public string IdentifierPart { get; init; } = "";

    /// <summary>A line starting with this is a preprocessor directive (<c>#</c> in C).</summary>
    public string? Preprocessor { get; init; }

    public BlockStyle Blocks { get; init; } = BlockStyle.Braces;

    /// <summary>For <see cref="BlockStyle.Keywords"/>: words that open a block when they start a statement.</summary>
    public IReadOnlyList<string> BlockOpeners { get; init; } = [];

    /// <summary>For <see cref="BlockStyle.Keywords"/>: words that open a block wherever they stand (<c>do</c>).</summary>
    public IReadOnlyList<string> BlockOpenersAnywhere { get; init; } = [];

    public IReadOnlyList<string> BlockClosers { get; init; } = ["end"];

    public Conditionals? Conditionals { get; init; }

    public NewlineRules? Newlines { get; init; }

    /// <summary>Once one of these stands outside brackets in a statement, its braces hold values (<c>p := Point{1, 2}</c>).</summary>
    public IReadOnlyList<string> ValueBracesInStatementAfter { get; init; } = [];

    /// <summary>Words that, followed by <c>:</c> at the start of a statement, form a statement of their own (<c>public:</c>).</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>A brace right after one of these holds values, not a block (<c>= { 1, 2 }</c>, <c>return { a, b }</c>).</summary>
    public IReadOnlyList<string> ValueBracesAfter { get; init; } = [];

    /// <summary>Words that never name a definition.</summary>
    public IReadOnlySet<string> Keywords { get; init; } = new HashSet<string>();

    /// <summary>Separators of a qualified name, such as <c>::</c> and <c>.</c>.</summary>
    public IReadOnlyList<string> Qualifiers { get; init; } = ["."];

    public IReadOnlyList<DefinitionRule> Definitions { get; init; } = [];

    /// <summary>First parameters a call does not pass, such as <c>self</c>.</summary>
    public IReadOnlyList<string> ImplicitParameters { get; init; } = [];

    public ParameterRules Parameters { get; init; } = ParameterRules.Default;

    /// <summary>Patterns of a variable declared with a type: <c>{type} {name}</c>, <c>{name} : {type}</c>, <c>{name} = new {type}</c>.</summary>
    public IReadOnlyList<string> Declarations { get; init; } = [];

    public OutlineRules Outline { get; init; } = OutlineRules.None;

    /// <summary>Hash of the definition's source text; part of every cache key built from it.</summary>
    public string Hash { get; init; } = "";

    private HashSet<string>? keywordSet;

    /// <summary>Thread-safe; looks up a span without allocating.</summary>
    public bool IsKeyword(ReadOnlySpan<char> word)
    {
        var set = keywordSet ?? Interlocked.CompareExchange(ref keywordSet, new HashSet<string>(Keywords, StringComparer.Ordinal), null) ?? keywordSet!;
        return set.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);
    }

    public bool MatchesFile(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var pattern in Files)
        {
            if (pattern.StartsWith("*.", StringComparison.Ordinal)
                ? name.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase)
                : string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
