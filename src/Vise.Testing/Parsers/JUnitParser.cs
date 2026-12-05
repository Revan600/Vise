using System.Xml.Linq;
using Vise.Abstractions.Testing;

namespace Vise.Testing.Parsers;

/// <summary>JUnit XML, written by most test runners (pytest, Jest, Gradle, go-junit-report, ...).</summary>
public sealed class JUnitParser(string filesGlob) : ITestResultParser
{
    public string Format => "junit";

    public TestOutcomes Parse(string resultsDirectory, string output)
    {
        var passed = new List<string>();
        var failed = new List<TestFailure>();
        foreach (var file in ResultFiles.Find(resultsDirectory, filesGlob))
        {
            foreach (var testCase in XDocument.Load(file).Descendants("testcase"))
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

        return new TestOutcomes(passed, failed);
    }
}
