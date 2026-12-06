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
        var problems = new List<string>();
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in ResultFiles.Find(resultsDirectory, filesGlob))
        {
            var document = XDocument.Load(file);
            foreach (var test in document.Descendants("test"))
            {
                var name = (string?)test.Attribute("name") ?? "";
                switch ((string?)test.Attribute("result"))
                {
                    case "Pass":
                        passed.Add(name);
                        break;
                    case "Fail":
                        failed.Add(new TestFailure(name, Message(test.Element("failure"))));
                        break;
                }

                if ((string?)test.Element("output") is { Length: > 0 } text)
                {
                    written[name] = text;
                }
            }

            // Failures outside any test: a class or collection fixture that threw, an assembly that did not load.
            foreach (var error in document.Descendants("errors").Elements("error"))
            {
                var where = string.Join(' ', new[] { (string?)error.Attribute("type"), (string?)error.Attribute("name") }.Where(s => s is { Length: > 0 }));
                problems.Add($"{(where.Length > 0 ? where + ": " : "")}{Message(error.Element("failure"))}".Trim());
            }
        }

        return new TestOutcomes(passed, failed) { Problems = problems, Output = written };
    }

    private static string Message(XElement? failure) =>
        ((string?)failure?.Element("message") ?? (string?)failure?.Attribute("message") ?? "").Trim();
}
