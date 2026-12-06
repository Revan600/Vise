using Vise.CodeIntel.Engine;

namespace Vise.CodeIntel;

/// <summary>The types a file declares its variables with, by the language's declaration patterns; the nearest declaration above wins.</summary>
internal sealed class DeclaredTypes
{
    private readonly Dictionary<string, List<(int Line, string Type)>> byName = new(StringComparer.Ordinal);

    public DeclaredTypes(FileStructure structure, IReadOnlyList<TokenPattern> patterns)
    {
        if (patterns.Count == 0)
        {
            return;
        }

        foreach (var statement in structure.Statements)
        {
            if (statement.IsDirective)
            {
                continue;
            }

            var tokens = structure.TokensOf(statement);
            for (var k = 0; k < tokens.Length; k++)
            {
                foreach (var pattern in patterns)
                {
                    if (pattern.Match(tokens, structure.Text, k, toEnd: false, out var match) >= 0 && match.Type.Length > 0)
                    {
                        if (!byName.TryGetValue(match.Name, out var list))
                        {
                            byName[match.Name] = list = [];
                        }

                        list.Add((tokens[match.Start].Line, match.Type));
                        break;
                    }
                }
            }
        }
    }

    /// <summary>The type of the nearest declaration of <paramref name="name"/> at or above <paramref name="line"/>, or null.</summary>
    public string? Of(string name, int line)
    {
        if (!byName.TryGetValue(name, out var list))
        {
            return null;
        }

        string? type = null;
        foreach (var (at, declared) in list)
        {
            if (at <= line)
            {
                type = declared;
            }
        }

        return type;
    }
}
