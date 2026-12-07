using System.Text;
using Vise.Cli.Running;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;

namespace Vise.Integration.Tests;

public sealed class TestClassNamesTests
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.BuiltIn();

    // A test class in the base, a class the work adds, and a class of the product the tests use.
    private static TestClassNames Names(IReadOnlyDictionary<string, byte[]?>? work = null)
    {
        (string Path, string Code)[] files =
        [
            ("tests/PlanTests.cs", "namespace Shop.Tests;\npublic class SupplyPlanTests\n{\n    public void ProbeShares() { }\n}\n"),
            ("src/Plan.cs", "namespace Shop;\npublic class SupplyPlan\n{\n    public int Count() => 0;\n}\n"),
        ];
        var builder = new IndexBuilder(Catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([.. files.Select(f => builder.Parse(f.Path, "h", Encoding.UTF8.GetBytes(f.Code), Catalog.ForFile(f.Path)!))]);
        var texts = files.ToDictionary(f => f.Path, f => (byte[]?)Encoding.UTF8.GetBytes(f.Code));
        var changes = work ?? new Dictionary<string, byte[]?>();
        foreach (var (path, content) in changes)
        {
            texts[path] = content;
        }

        var code = new CodeIndex(() => tree, () => changes, p => texts.GetValueOrDefault(p), builder);
        return new TestClassNames(code, [Glob.ToRegex("tests/**/*.cs")]);
    }

    [Fact]
    public void A_test_class_is_taken_plain_or_qualified_and_a_test_of_it_is_sent_to_its_class()
    {
        var names = Names();

        Assert.Null(names.Refusal("SupplyPlanTests"));
        Assert.Null(names.Refusal("Shop.Tests.SupplyPlanTests"));
        Assert.Equal("SupplyPlanTests.ProbeShares is a test of SupplyPlanTests: name SupplyPlanTests", names.Refusal("SupplyPlanTests.ProbeShares"));
        Assert.Equal("SupplyPlanTests.Missing is a test of SupplyPlanTests: name SupplyPlanTests", names.Refusal("SupplyPlanTests.Missing"));
        Assert.Equal("ProbeShares is a test of SupplyPlanTests: name SupplyPlanTests", names.Refusal("ProbeShares"));
    }

    [Fact]
    public void A_class_outside_the_test_files_or_nowhere_is_no_test_class_until_the_work_adds_one()
    {
        var added = Names(new Dictionary<string, byte[]?>
        {
            ["tests/TripTests.cs"] = Encoding.UTF8.GetBytes("namespace Shop.Tests;\npublic class TripTests\n{\n}\n"),
        });

        Assert.Equal("no test class SupplyPlan in the test files", Names().Refusal("SupplyPlan"));
        Assert.Equal("no test class TripTests in the test files", Names().Refusal("TripTests"));
        Assert.Null(added.Refusal("TripTests"));
    }
}
