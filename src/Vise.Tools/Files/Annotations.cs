using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;

namespace Vise.Tools.Files;

/// <summary>The notes grep puts after match lines: the named block each one stands in, by the project's rules.</summary>
internal sealed partial class Annotations(IReadOnlyList<AnnotationRule> rules)
{
    private readonly (Func<string, bool> Takes, AnnotationRule Rule)[] compiled = [.. rules.Select(r => (Glob.Matcher(r.Glob), r))];

    public static Annotations None { get; } = new([]);

    public AnnotationRule? For(string path) => compiled.FirstOrDefault(c => c.Takes(path)).Rule;

    /// <summary>The block line <paramref name="index"/> of <paramref name="lines"/> stands in; empty when it has none.</summary>
    public static string Owner(string[] lines, int index, AnnotationRule rule)
    {
        var indent = lines[index].Length - lines[index].TrimStart().Length;
        for (var i = index; i >= 0; i--)
        {
            var m = KeyLine().Match(lines[i]);
            if (!m.Success)
            {
                continue;
            }

            var at = m.Groups["indent"].Length + m.Groups["dash"].Length;
            var key = m.Groups["key"].Value;
            var value = m.Groups["rest"].Value.Trim().Trim('\'', '"');
            if (value.Length > 0 && rule.Keys.Contains(key) && (i == index || at <= indent))
            {
                var label = rule.Sections.GetValueOrDefault(TopKey(lines, index) ?? "", rule.Label);
                return label.Length == 0 ? value : $"{label} {value}";
            }

            if (at == 0 && i != index)
            {
                return key;
            }
        }

        return "";
    }

    private static string? TopKey(string[] lines, int index)
    {
        for (var i = index; i >= 0; i--)
        {
            if (KeyLine().Match(lines[i]) is { Success: true } m && m.Groups["indent"].Length + m.Groups["dash"].Length == 0)
            {
                return m.Groups["key"].Value;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?<dash>-[ \t]+)?(?<key>[A-Za-z_][\w.-]*)[ \t]*:(?<rest>.*)$")]
    private static partial Regex KeyLine();
}
