using System.Xml.Linq;
using Vise.Abstractions.Testing;

namespace Vise.Testing.Parsers;

/// <summary>Visual Studio test results (<c>dotnet test --logger trx</c>).</summary>
public sealed class TrxParser(string filesGlob) : ITestResultParser
{
    private static readonly XNamespace Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    public string Format => "trx";

    public TestOutcomes Parse(string resultsDirectory, string output)
    {
        var passed = new List<string>();
        var failed = new List<TestFailure>();
        var problems = new List<string>();
        var written = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in ResultFiles.Find(resultsDirectory, filesGlob))
        {
            var document = XDocument.Load(file);
            // A data-driven test is a parent with its cases inside: the cases are the tests, the parent only sums them.
            foreach (var result in document.Descendants(Ns + "UnitTestResult").Where(r => r.Element(Ns + "InnerResults") is null))
            {
                var name = (string?)result.Attribute("testName") ?? "";
                switch ((string?)result.Attribute("outcome"))
                {
                    case "Passed":
                        passed.Add(name);
                        break;
                    case "Failed" or "Error" or "Timeout" or "Aborted":
                        failed.Add(new TestFailure(name, (string?)result.Descendants(Ns + "Message").FirstOrDefault() ?? ""));
                        break;
                }

                if ((string?)result.Descendants(Ns + "StdOut").FirstOrDefault() is { Length: > 0 } stdout)
                {
                    written[name] = stdout;
                }
            }

            // A run that aborted (the test host crashed, a class failed to load) says so only in its summary.
            var before = problems.Count;
            foreach (var info in document.Descendants(Ns + "RunInfo").Where(i => (string?)i.Attribute("outcome") is "Error" or "Failed"))
            {
                problems.Add(((string?)info.Element(Ns + "Text") ?? "the run reports an error").Trim());
            }

            if (problems.Count == before && document.Descendants(Ns + "ResultSummary").FirstOrDefault() is { } summary
                && (string?)summary.Attribute("outcome") is "Aborted" or "Error")
            {
                problems.Add($"the run's outcome is {(string?)summary.Attribute("outcome")}");
            }
        }

        return new TestOutcomes(passed, failed) { Problems = problems, Output = written };
    }
}
