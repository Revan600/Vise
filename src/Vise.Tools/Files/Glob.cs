using System.Text;
using System.Text.RegularExpressions;

namespace Vise.Tools.Files;

/// <summary>
/// Path globs: <c>**</c> any folders, <c>*</c> within one name, <c>?</c> one character, <c>{a,b}</c> either. A brace
/// without its partner is a plain character. Matching takes time linear in the path, whatever the glob.
/// </summary>
public static class Glob
{
    public static Regex ToRegex(string pattern)
    {
        var grouping = Balanced(pattern);
        var regex = new StringBuilder("^");
        var braces = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                var slash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                regex.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else
            {
                regex.Append(c switch
                {
                    '*' => "[^/]*",
                    '?' => "[^/]",
                    '{' when grouping => Open(ref braces),
                    '}' when grouping && braces > 0 => Close(ref braces),
                    ',' when braces > 0 => "|",
                    _ => Regex.Escape(c.ToString()),
                });
            }
        }

        // No backtracking: a glob of many stars over a long path cannot take exponential time.
        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    /// <summary>As ripgrep matches: a glob without a slash is matched against the file name in any folder.</summary>
    public static Func<string, bool> Matcher(string pattern)
    {
        // "./x" anchors at the root: the files of the root itself, not a name in any folder.
        if (pattern.StartsWith("./", StringComparison.Ordinal))
        {
            return ToRegex(pattern[2..]).IsMatch;
        }

        var regex = ToRegex(pattern);
        return pattern.Contains('/', StringComparison.Ordinal)
            ? regex.IsMatch
            : path => regex.IsMatch(path[(path.LastIndexOf('/') + 1)..]);
    }

    // Every { has its } and no } comes first: only then are braces alternatives.
    private static bool Balanced(string pattern)
    {
        var depth = 0;
        foreach (var c in pattern)
        {
            depth += c switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth < 0)
            {
                return false;
            }
        }

        return depth == 0;
    }

    private static string Open(ref int braces)
    {
        braces++;
        return "(?:";
    }

    private static string Close(ref int braces)
    {
        braces--;
        return ")";
    }
}
