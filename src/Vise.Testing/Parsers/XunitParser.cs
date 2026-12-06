using System.Xml.Linq;
using Vise.Abstractions.Testing;

namespace Vise.Testing.Parsers;

/// <summary>xUnit's own XML (<c>-xml results.xml</c> of the xUnit console and in-process runners, v2 and v3).</summary>
public sealed class XunitParser(string filesGlob) : ITestResultParser
{
    public string Format => "xunit";

    public TestOutcomes Parse(string resultsDirectory, string output)
    {
        var passed = new List<string>();
        var failed = new List<TestFailure>();
        foreach (var file in ResultFiles.Find(resultsDirectory, filesGlob))
        {
            foreach (var test in XDocument.Load(file).Descendants("test"))
            {
                var name = (string?)test.Attribute("name") ?? "";
                switch ((string?)test.Attribute("result"))
                {
                    case "Pass":
                        passed.Add(name);
                        break;
                    case "Fail":
                        var failure = test.Element("failure");
                        var message = ((string?)failure?.Element("message") ?? (string?)failure?.Attribute("message") ?? "").Trim();
                        failed.Add(new TestFailure(name, message));
                        break;
                }
            }
        }

        return new TestOutcomes(passed, failed);
    }
}
