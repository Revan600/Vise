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

    private static CodeIndex Index(params (string Path, string Code)[] files)
    {
        var builder = new IndexBuilder(Catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([.. files.Select(f => builder.Parse(f.Path, "h", Encoding.UTF8.GetBytes(f.Code), Catalog.ForFile(f.Path)!))]);
        var texts = files.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Code));
        return new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p => texts.GetValueOrDefault(p), builder);
    }

    [Fact]
    public void Exact_references_in_late_files_are_not_cut_by_name_only_ones_in_early_files()
    {
        var early = string.Concat(Enumerable.Range(0, 5).Select(n => $"void F{n}() {{ x.Build(); }}\n"));
        var index = Index(("a.cs", $"class A {{ {early} }}"), ("z.cs", "class Z { void Run(Maker m) { m.Build(); } }\nclass Maker { public void Build() {} }\n"));

        var found = index.References("Maker.Build", "", 3);

        Assert.Equal(3, found.Count);
        Assert.True(found[0].Exact, string.Join("; ", found));
        Assert.Equal("z.cs", found[0].Path);
    }

    [Fact]
    public void A_field_initialiser_of_the_class_is_in_its_scope()
    {
        var index = Index(("a.cs", "class Cart\n{\n    int limit = Total();\n    int Total() => 1;\n}\n"));

        Assert.Contains(index.References("Cart.Total", "", 10), r => r.Line == 3 && r.Exact);
    }

    [Theory]
    [InlineData("a.py", "def run():\n    send(count=1)\n", false)]
    [InlineData("a.py", "def run():\n    count = 1\n", true)]
    [InlineData("a.go", "func run() {\n\ti++\n\tcount(x)\n}\n", false)]
    [InlineData("a.go", "func run() {\n\tcount++\n}\n", true)]
    public void A_named_argument_or_a_name_after_an_increment_on_the_line_before_is_no_write(string file, string code, bool write)
    {
        var index = Index((file, code));

        Assert.Equal(write, index.References("count", "", 10, writesOnly: true).Count > 0);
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

    [Fact]
    public void ReferencesMany_reads_each_matching_file_once_and_filters_by_language()
    {
        var files = new (string Path, string Code)[]
        {
            ("src/a.cpp", "struct Box { int Width() { return 1; } int Height() { return 2; } };\n"),
            ("src/use.cpp", "int f(Box b) { return b.Width() + b.Height(); }\n"),
            ("vendor/wpt.js", "function run(b) { return b.Width() + b.Height(); }\n"),
        };
        var builder = new IndexBuilder(Catalog, SourceText.Utf8Only);
        var tree = new TreeIndex([.. files.Select(f => builder.Parse(f.Path, "h", Encoding.UTF8.GetBytes(f.Code), Catalog.ForFile(f.Path)!))]);
        var texts = files.ToDictionary(f => f.Path, f => Encoding.UTF8.GetBytes(f.Code));
        var reads = new System.Collections.Concurrent.ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var index = new CodeIndex(() => tree, () => new Dictionary<string, byte[]?>(), p =>
        {
            reads.AddOrUpdate(p, 1, (_, n) => n + 1);
            return texts.GetValueOrDefault(p);
        }, builder);

        var results = index.ReferencesMany([
            new ReferenceQuery("Box::Width", 10, Language: "cpp"),
            new ReferenceQuery("Box::Height", 10, Language: "cpp"),
        ], "", TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);
        Assert.Contains(results[0], r => r.Path == "src/use.cpp" && r.Exact);
        Assert.Contains(results[1], r => r.Path == "src/use.cpp" && r.Exact);
        Assert.DoesNotContain(results[0], r => r.Path == "vendor/wpt.js");
        Assert.False(reads.ContainsKey("vendor/wpt.js"));
        Assert.Equal(1, reads["src/use.cpp"]);
    }

    [Fact]
    public void ReferencesMany_honors_cancellation()
    {
        var index = Index(("a.cs", "class A { void F() {} }"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            index.ReferencesMany([new ReferenceQuery("A.F", 10)], "", cts.Token));
    }
}
