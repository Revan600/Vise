using System.Globalization;
using System.Xml.Linq;
using Vise.Abstractions.Testing;

namespace Vise.Testing.Parsers;

/// <summary>
/// JUnit XML, written by most test runners (pytest, Jest, Gradle, go-junit-report, ...), with or without a namespace. A
/// suite whose <c>tests</c> total is larger than what it lists counts the rest, less its failures, errors, skips and
/// disabled tests, as passed without names (a runner that reports only failures and totals). A failure or error of a
/// suite itself, outside its test cases, is a problem of the run.
/// </summary>
public sealed class JUnitParser(string filesGlob) : ITestResultParser
{
    public string Format => "junit";

    public TestOutcomes Parse(string resultsDirectory, string output)
    {
        var passed = new List<string>();
        var failed = new List<TestFailure>();
        var problems = new List<string>();
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        var unnamed = 0;
        foreach (var file in ResultFiles.Find(resultsDirectory, filesGlob))
        {
            var document = XDocument.Load(file);
            foreach (var suite in All(document, "testsuite").Where(s => !All(s, "testsuite").Any()))
            {
                var cases = All(suite, "testcase").ToList();
                var listed = cases.Count(c => Child(c, "failure") is null && Child(c, "error") is null && Child(c, "skipped") is null);
                unnamed += Math.Max(0, Count(suite, "tests") - Count(suite, "failures") - Count(suite, "errors") - Count(suite, "skipped")
                    - Count(suite, "disabled") - listed);
            }

            // A suite of suites can fail on its own too: its setup, a module that would not import.
            foreach (var suite in All(document, "testsuite"))
            {
                foreach (var problem in suite.Elements().Where(e => e.Name.LocalName is "error" or "failure"))
                {
                    problems.Add($"suite {(string?)suite.Attribute("name")}: {Message(problem)}");
                }
            }

            foreach (var testCase in All(document, "testcase"))
            {
                var name = (string?)testCase.Attribute("classname") is { Length: > 0 } cls
                    ? $"{cls}.{(string?)testCase.Attribute("name")}"
                    : (string?)testCase.Attribute("name") ?? "";
                if (Child(testCase, "skipped") is not null)
                {
                    continue;
                }

                if ((Child(testCase, "failure") ?? Child(testCase, "error")) is { } problem)
                {
                    failed.Add(new TestFailure(name, Message(problem)));
                }
                else
                {
                    passed.Add(name);
                }

                if ((string?)Child(testCase, "system-out") is { Length: > 0 } text)
                {
                    written[name] = text;
                }
            }
        }

        return new TestOutcomes(passed, failed, unnamed) { Problems = problems, Output = written };
    }

    // Element names without their namespace: some runners write the schema's namespace, most write none.
    private static IEnumerable<XElement> All(XContainer container, string name) => container.Descendants().Where(e => e.Name.LocalName == name);

    private static XElement? Child(XElement element, string name) => element.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static string Message(XElement problem) => (string?)problem.Attribute("message") is { Length: > 0 } m ? m : problem.Value.Trim();

    private static int Count(XElement suite, string attribute) =>
        int.TryParse((string?)suite.Attribute(attribute), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
