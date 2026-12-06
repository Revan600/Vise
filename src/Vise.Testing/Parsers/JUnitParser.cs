using System.Xml.Linq;
using Vise.Abstractions.Testing;

namespace Vise.Testing.Parsers;

/// <summary>
/// JUnit XML, written by most test runners (pytest, Jest, Gradle, go-junit-report, ...). A suite whose <c>tests</c> total is
/// larger than what it lists counts the rest, less its failures, errors and skips, as passed without names (a runner that
/// reports only failures and totals).
/// </summary>
public sealed class JUnitParser(string filesGlob) : ITestResultParser
{
    public string Format => "junit";

    public TestOutcomes Parse(string resultsDirectory, string output)
    {
        var passed = new List<string>();
        var failed = new List<TestFailure>();
        var unnamed = 0;
        foreach (var file in ResultFiles.Find(resultsDirectory, filesGlob))
        {
            var document = XDocument.Load(file);
            foreach (var suite in document.Descendants("testsuite").Where(s => !s.Descendants("testsuite").Any()))
            {
                var listed = suite.Descendants("testcase").Count(c => c.Element("failure") is null && c.Element("error") is null && c.Element("skipped") is null);
                unnamed += Math.Max(0, Count(suite, "tests") - Count(suite, "failures") - Count(suite, "errors") - Count(suite, "skipped") - listed);
            }

            foreach (var testCase in document.Descendants("testcase"))
            {
                var name = (string?)testCase.Attribute("classname") is { Length: > 0 } cls
                    ? $"{cls}.{(string?)testCase.Attribute("name")}"
                    : (string?)testCase.Attribute("name") ?? "";
                if (testCase.Element("skipped") is not null)
                {
                    continue;
                }

                var problem = testCase.Element("failure") ?? testCase.Element("error");
                if (problem is null)
                {
                    passed.Add(name);
                }
                else
                {
                    failed.Add(new TestFailure(name, (string?)problem.Attribute("message") is { Length: > 0 } m ? m : problem.Value.Trim()));
                }
            }
        }

        return new TestOutcomes(passed, failed, unnamed);
    }

    private static int Count(XElement suite, string attribute) =>
        int.TryParse((string?)suite.Attribute(attribute), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
}
