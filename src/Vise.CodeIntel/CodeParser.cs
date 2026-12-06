using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel;

/// <summary>Text to definitions for one language: lexer, structure, rules.</summary>
public sealed class CodeParser(LanguageDefinition language)
{
    private readonly Lexer lexer = new(language);
    private readonly DefinitionFinder finder = new(language);

    public LanguageDefinition Language => language;

    public List<Definition> Definitions(string text) => finder.Find(FileStructure.Build(text, lexer.Tokenize(text), language));
}
