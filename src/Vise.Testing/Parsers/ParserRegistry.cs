using Vise.Abstractions.Testing;
using Vise.Config;
using Vise.Config.Project;

namespace Vise.Testing.Parsers;

/// <summary>The built-in result formats; <c>exit-code</c> reads no results and judges the run by its exit code alone.</summary>
public static class ParserRegistry
{
    public const string ExitCode = "exit-code";

    public static ITestResultParser? Create(ResultsConfig results)
    {
        var files = results.Files ?? "";
        return results.Format switch
        {
            "trx" => new TrxParser(files.Length > 0 ? files : "**/*.trx"),
            "junit" => new JUnitParser(files.Length > 0 ? files : "**/*.xml"),
            "xunit" => new XunitParser(files.Length > 0 ? files : "**/*.xml"),
            "lines" => new LinesParser(results.PassPattern, results.FailPattern),
            ExitCode => null,
            var other => throw new ConfigException($"unknown test result format '{other}'; known: trx, junit, xunit, lines, {ExitCode}"),
        };
    }
}
