using Vise.Tools.Files;

namespace Vise.Testing.Parsers;

internal static class ResultFiles
{
    /// <param name="glob">Relative to the results folder; default every file in it.</param>
    public static IEnumerable<string> Find(string resultsDirectory, string glob)
    {
        if (!Directory.Exists(resultsDirectory))
        {
            return [];
        }

        var pattern = Glob.ToRegex(glob.Length > 0 ? glob : "**/*");
        return Directory.EnumerateFiles(resultsDirectory, "*", SearchOption.AllDirectories)
            .Where(f => pattern.IsMatch(Path.GetRelativePath(resultsDirectory, f).Replace('\\', '/')));
    }
}
