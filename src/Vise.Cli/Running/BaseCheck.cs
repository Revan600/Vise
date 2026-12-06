using System.Text.RegularExpressions;
using Vise.CodeIntel;
using Vise.Config.Project;
using Vise.Testing;
using Vise.Tools.Files;

namespace Vise.Cli.Running;

/// <summary>
/// The tests a brief names, run on the base before the agent starts: the agent then knows which failures were there
/// before it. A name counts when it stands in inline code and the code index defines it in a test file.
/// </summary>
internal static partial class BaseCheck
{
    public static async Task<string?> RunAsync(string brief, ProjectConfig config, CodeIndex code, TestRunner tests, CancellationToken cancellationToken)
    {
        if (config.Tests is not { BaseCheck: true } settings || settings.Files.Count == 0)
        {
            return null;
        }

        var names = NamedTests(brief, config, code).Select(t => t.Name).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            return null;
        }

        var run = await tests.RunAsync(new Dictionary<string, byte[]?>(), names, build: true, cancellationToken);
        return $"BASE CHECK (the tests the brief names, run on the base before your change: {string.Join(", ", names)})\n{TestRunText.Format(run)}";
    }

    /// <summary>The tests the brief names in inline code, with the test file the code index defines each in.</summary>
    public static IEnumerable<(string Name, string File)> NamedTests(string brief, ProjectConfig config, CodeIndex code)
    {
        var testFiles = (config.Tests?.Files ?? []).Select(Glob.ToRegex).ToList();
        foreach (var name in InlineName().Matches(brief).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal))
        {
            if (code.Find(name).Select(at => at.File.Path).FirstOrDefault(path => testFiles.Any(glob => glob.IsMatch(path))) is { } file)
            {
                yield return (name, file);
            }
        }
    }

    [GeneratedRegex(@"`(?<name>[A-Za-z_][A-Za-z0-9_]*(?:(?:\.|::)[A-Za-z_][A-Za-z0-9_]*)*)`")]
    private static partial Regex InlineName();
}
