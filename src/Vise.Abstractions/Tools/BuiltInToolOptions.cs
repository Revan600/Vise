namespace Vise.Abstractions.Tools;

/// <summary>How grep answers: its limits, the symbol card for bare names, and the notes it puts on matches.</summary>
public sealed record GrepOptions
{
    /// <summary>Matches shown per file; the rest are counted.</summary>
    public int MaxPerFile { get; set; } = 20;

    /// <summary>The most characters of one answer; a larger one becomes a count per file and its first matches.</summary>
    public int BudgetChars { get; set; } = 8_000;

    public int MaxContext { get; set; } = 20;

    public int MaxLineChars { get; set; } = 300;

    /// <summary>A bare name answers with where it is defined and used, not with raw lines.</summary>
    public bool SymbolCards { get; set; } = true;

    public int CardUses { get; set; } = 20;

    public int CardMentions { get; set; } = 8;

    /// <summary>Notes put after match lines of files a rule's glob takes, first rule first.</summary>
    public List<AnnotationRule> Annotate { get; set; } = [new()];
}

/// <summary>
/// Names the indented block a match stands in: the nearest key of <see cref="Keys"/> above it at the same or a lower
/// indent gives <c>&lt;- label value</c>; a top-level key reached first gives <c>&lt;- key</c>.
/// </summary>
public sealed record AnnotationRule
{
    public string Glob { get; set; } = "*.{yaml,yml}";

    public List<string> Keys { get; set; } = ["name", "label", "id"];

    /// <summary>The word before the value; empty for none.</summary>
    public string Label { get; set; } = "";

    /// <summary>Top-level key to the word used under it instead of <see cref="Label"/>, such as <c>tests</c> to <c>test</c>.</summary>
    public Dictionary<string, string> Sections { get; set; } = [];
}

public sealed record ReadOptions
{
    /// <summary>A file larger than this read without a range answers with its outline, at most this long; 0 always reads.</summary>
    public int OutlineOverChars { get; set; } = 12_000;

    /// <summary>The longest line of an outline (read, symbols, md_outline): a long signature is cut, a summary left out; 0 for no limit.</summary>
    public int OutlineLineChars { get; set; } = 180;
}

/// <summary>A built-in tool's description as the project wants it.</summary>
public sealed record ToolText
{
    /// <summary>Replaces the description.</summary>
    public string? Description { get; init; }

    /// <summary>Appended to the description.</summary>
    public string? Note { get; init; }
}
