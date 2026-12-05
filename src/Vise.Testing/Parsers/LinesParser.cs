using System.Text.RegularExpressions;
using Vise.Abstractions.Testing;

namespace Vise.Testing.Parsers;

/// <summary>Pass and fail lines in the output, matched by the project's regular expressions (<c>go test -v</c>, a custom runner, ...).</summary>
public sealed class LinesParser(string passPattern, string failPattern) : ITestResultParser
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private readonly Regex pass = new(passPattern, RegexOptions.Multiline | RegexOptions.CultureInvariant, Timeout);
    private readonly Regex fail = new(failPattern, RegexOptions.Multiline | RegexOptions.CultureInvariant, Timeout);

    public string Format => "lines";

    public TestOutcomes Parse(string resultsDirectory, string output)
    {
        var text = output.Replace("\r\n", "\n", StringComparison.Ordinal);
        var passed = pass.Matches(text).Select(m => m.Groups["name"].Value.Trim()).ToList();
        var failed = fail.Matches(text)
            .Select(m => new TestFailure(m.Groups["name"].Value.Trim(), m.Groups["message"].Success ? m.Groups["message"].Value.Trim() : ""))
            .ToList();
        return new TestOutcomes(passed, failed);
    }
}
