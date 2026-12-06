using System.Text;
using System.Text.RegularExpressions;

namespace Vise.Tools.Files;

/// <summary>Path globs: <c>**</c> any folders, <c>*</c> within one name, <c>?</c> one character, <c>{a,b}</c> either.</summary>
public static class Glob
{
    public static Regex ToRegex(string pattern)
    {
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
                    '{' => Open(ref braces),
                    '}' when braces > 0 => Close(ref braces),
                    ',' when braces > 0 => "|",
                    _ => Regex.Escape(c.ToString()),
                });
            }
        }

        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    /// <summary>As ripgrep matches: a glob without a slash is matched against the file name in any folder.</summary>
    public static Func<string, bool> Matcher(string pattern)
    {
        var regex = ToRegex(pattern);
        return pattern.Contains('/', StringComparison.Ordinal)
            ? regex.IsMatch
            : path => regex.IsMatch(path[(path.LastIndexOf('/') + 1)..]);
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
