using System.Text;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

namespace Vise.CodeIntel.Tests;

public sealed class NarrowingTests
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.BuiltIn();

    private static string Range(string file, string code, string name) =>
        new CodeParser(Catalog.ForFile(file)!).Definitions(code).First(d => d.Name == name) is var d
            ? $"{d.MinArguments}..{(d.MaxArguments == int.MaxValue ? "*" : d.MaxArguments.ToString(System.Globalization.CultureInfo.InvariantCulture))}"
            : "";

    [Theory]
    [InlineData("a.cpp", "int f(int a, int b = 1, ...) { return a; }", "f", "1..*")]
    [InlineData("a.cpp", "void g(void);", "g", "0..0")]
    [InlineData("a.cpp", "std::map<int, int> h(std::pair<int, int> p, int n);", "h", "2..2")]
    [InlineData("a.py", "class C:\n    def total(self, items, rate=0.1):\n        pass\n", "total", "1..2")]
    [InlineData("a.py", "def run(*args, **kwargs):\n    pass\n", "run", "0..*")]
    [InlineData("a.rs", "impl C { fn total(&self, n: u32) -> u32 { n } }", "total", "1..1")]
    [InlineData("A.cs", "class C { int Sum(params int[] xs) => 0; }", "Sum", "0..*")]
    [InlineData("a.go", "func F[T any](a T, b int) {\n}\n", "F", "2..2")]
    [InlineData("a.ts", "class C { add<T>(x: T): void {} }", "add", "1..1")]
    [InlineData("a.py", "def f(a, *, b):\n    pass\n", "f", "2..2")]
    [InlineData("a.py", "def f(a, /, b=1):\n    pass\n", "f", "1..2")]
    [InlineData("a.py", "def f(params):\n    pass\n", "f", "1..1")]
    [InlineData("a.js", "function f(params) {}", "f", "1..1")]
    [InlineData("a.go", "func f(params int) {\n}\n", "f", "1..1")]
    [InlineData("A.cs", "class C { int Sum(Dictionary<string, int> map, int n) => 0; }", "Sum", "2..2")]
    public void Definitions_know_how_many_arguments_a_call_passes(string file, string code, string name, string range) =>
        Assert.Equal(range, Range(file, code, name));

    [Fact]
    public void References_narrow_by_declared_type_and_by_arguments()
    {
        var code = """
            class Prices { public int Total(int a, int b) => a + b; }
            class Taxes { public int Total(int a) => a; }
            class Use
            {
                void Run(Prices p, Taxes t)
                {
                    var q = new Prices();
                    p.Total(1, 2);
                    t.Total(1);
                    q.Total(1);
                    Make().Total(3, 4);
                }
            }
            """;
        var builder = new IndexBuilder(Catalog, SourceText.Utf8Only);
        var baseIndex = new TreeIndex([builder.Parse("Use.cs", "h", Encoding.UTF8.GetBytes(code), Catalog.ForFile("Use.cs")!)]);
        var index = new CodeIndex(() => baseIndex, () => new Dictionary<string, byte[]?>(), _ => Encoding.UTF8.GetBytes(code), builder);

        Assert.Equal(
            ["1 True scope", "8 True type", "2 False name", "9 False other type", "10 False arguments", "11 False name"],
            index.References("Prices.Total", "", 50).Select(r => $"{r.Line} {r.Exact} {r.Why}"));
        Assert.Equal([9, 10], index.References("Total", "", 50, arguments: 1).Select(r => r.Line));
    }

    [Theory]
    [InlineData("f(a < b, c);", 2)]
    [InlineData("f(x > 0, y);", 2)]
    [InlineData("f(a < b, c > d, e);", 3)]
    public void A_call_with_comparisons_passes_what_its_commas_say(string call, int count)
    {
        var code = $"class C {{ void Run() {{ {call} }} }}";
        var builder = new IndexBuilder(Catalog, SourceText.Utf8Only);
        var baseIndex = new TreeIndex([builder.Parse("C.cs", "h", Encoding.UTF8.GetBytes(code), Catalog.ForFile("C.cs")!)]);
        var index = new CodeIndex(() => baseIndex, () => new Dictionary<string, byte[]?>(), _ => Encoding.UTF8.GetBytes(code), builder);

        Assert.Equal(count, Assert.Single(index.References("f", "", 50)).Arguments);
    }
}
