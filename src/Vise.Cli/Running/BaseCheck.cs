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

        var testFiles = settings.Files.Select(Glob.ToRegex).ToList();
        var names = InlineName().Matches(brief).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal)
            .Where(name => code.Find(name).Any(at => testFiles.Any(glob => glob.IsMatch(at.File.Path))))
            .ToList();
        if (names.Count == 0)
        {
            return null;
        }

        var run = await tests.RunAsync(new Dictionary<string, byte[]?>(), names, build: true, cancellationToken);
        return $"BASE CHECK (the tests the brief names, run on the base before your change: {string.Join(", ", names)})\n{TestRunText.Format(run)}";
    }

    [GeneratedRegex(@"`(?<name>[A-Za-z_][A-Za-z0-9_]*(?:(?:\.|::)[A-Za-z_][A-Za-z0-9_]*)*)`")]
    private static partial Regex InlineName();
}
