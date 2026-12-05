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
        foreach (var file in ResultFiles.Find(resultsDirectory, filesGlob))
        {
            foreach (var result in XDocument.Load(file).Descendants(Ns + "UnitTestResult"))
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
            }
        }

        return new TestOutcomes(passed, failed);
    }
}
