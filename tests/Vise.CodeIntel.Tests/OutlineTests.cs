using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Tests;

/// <summary>What an outline shows of a definition: its header on one line and the first sentence of its doc comment.</summary>
public sealed class OutlineTests
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.BuiltIn();

    private static List<string> Outline(string language, string code) =>
        [.. new CodeParser(Catalog.Named(language)!).Definitions(code).Select(d => $"{d.Qualified} | {d.Signature} | {d.Summary}")];

    [Fact]
    public void Csharp_signatures_without_attributes_bodies_or_values_and_xml_summaries()
    {
        var defs = Outline("csharp", """
            namespace Shop;

            /// <summary>
            /// Prices a cart. Takes discounts into account.
            /// </summary>
            [Serializable]
            public sealed class Pricing<T> where T : IItem
            {
                /// <summary>Finds <see cref="T:Shop.Rate"/> for <paramref name="item"/>.</summary>
                /// <param name="item">The item.</param>
                [Obsolete("old")]
                public decimal Rate(T item, Func<int, int> map,
                    int count = 1) => map(count) * 2;

                // The rate when nothing else applies.
                public const decimal Base = 1.5m;

                public Func<int, bool> Check => x => x > 0;

                private int hidden; private int beside;
            }
            """);

        Assert.Equal(
        [
            "Shop | namespace Shop | ",
            "Shop.Pricing | public sealed class Pricing<T> where T : IItem | Prices a cart.",
            "Shop.Pricing.Rate | public decimal Rate(T item, Func<int, int> map, int count = 1) | Finds Shop.Rate for item.",
            "Shop.Pricing.Base | public const decimal Base | The rate when nothing else applies.",
            "Shop.Pricing.Check | public Func<int, bool> Check | ",
            "Shop.Pricing.hidden | private int hidden | ",
            "Shop.Pricing.beside | private int beside | ",
        ], defs);
    }

    [Fact]
    public void Python_docstrings_decorators_and_comments()
    {
        var defs = Outline("python", """"
            # Rates for the shop.
            RATE: float = 1.5

            @dataclass
            class Cart:
                '''A cart of items.

                More words.
                '''

                # Adds one item.
                @staticmethod
                def add(item, count: int = 1) -> "Cart":
                    return Cart()

            def total(cart):
                r"""Sums the cart. Rounds down."""
                return 0
            """");

        Assert.Equal(
        [
            "RATE | RATE: float | Rates for the shop.",
            "Cart | class Cart | A cart of items.",
            "Cart.add | def add(item, count: int = 1) -> \"Cart\" | Adds one item.",
            "total | def total(cart) | Sums the cart.",
        ], defs);
    }

    [Fact]
    public void Typescript_keeps_arrows_inside_types()
    {
        var defs = Outline("typescript", """
            /**
             * Loads a page.
             * @param url where from
             */
            export async function load(url: string, done: (x: number) => void): Promise<(x: number) => string> {
                return fetch(url);
            }

            export class View {
                handler: (x: number) => string;
            }

            export const twice = (x: number): number => x * 2;
            """);

        Assert.Equal(
        [
            "load | export async function load(url: string, done: (x: number) => void): Promise<(x: number) => string> | Loads a page.",
            "View | export class View | ",
            "View.handler | handler: (x: number) => string | ",
            "twice | export const twice = (x: number): number => x * 2 | ",
        ], defs);
    }

    [Fact]
    public void Go_rust_java_and_cpp_headers_and_line_comments()
    {
        Assert.Equal(
        [
            "shop | package shop | ",
            "Total | func Total(items []Item, rate float64) (float64, error) | Total sums the items.",
            "Limit | var Limit | Limit caps a cart.",
        ], Outline("go", """
            package shop

            // Total sums the items.
            // It never fails on an empty cart.
            func Total(items []Item, rate float64) (float64, error) {
                return 0, nil
            }

            // Limit caps a cart.
            var Limit = 10
            """));

        Assert.Equal(
        [
            "Cart | pub struct Cart | A cart.",
            "Cart::items | items: Vec<u32> | ",
            "total | pub fn total<T: Into<f64>>(items: &[T]) -> f64 where T: Copy | Sums items.",
        ], Outline("rust", """
            /// A cart.
            #[derive(Debug, Clone)]
            pub struct Cart {
                items: Vec<u32>,
            }

            /// Sums items.
            pub fn total<T: Into<f64>>(items: &[T]) -> f64 where T: Copy {
                0.0
            }
            """));

        Assert.Equal(
        [
            "Cart | public class Cart | A cart.",
            "Cart.total | public int total(List<Map<String, Integer>> items) | Sums items.",
        ], Outline("java", """
            /** A cart. */
            public class Cart {
                /**
                 * Sums items. Returns zero for none.
                 */
                @Override
                @SuppressWarnings("unchecked")
                public int total(List<Map<String, Integer>> items) {
                    return 0;
                }
            }
            """));

        Assert.Equal(
        [
            "Cart | class Cart : public Base | A cart.",
            "Cart::total | virtual int total() const | Sums items.",
        ], Outline("cpp", """
            /* A cart. */
            class Cart : public Base {
            public:
                // Sums items.
                [[nodiscard]] virtual int total() const = 0;
            };
            """));
    }

    [Fact]
    public void A_comment_not_right_above_or_on_a_line_of_code_is_no_summary()
    {
        var defs = Outline("csharp", """
            class A
            {
                // Lonely.

                int x; int y;
                int z; /* tail */
                int w;
            }
            """);

        Assert.Equal(["A | class A | ", "A.x | int x | ", "A.y | int y | ", "A.z | int z | ", "A.w | int w | "], defs);
    }

    [Fact]
    public void A_block_comment_after_code_documents_nothing_below_it_even_under_another_comment()
    {
        var defs = new CodeParser(Catalog.Named("csharp")!).Definitions("""
            /* File header */
            class Foo {
                int a = 1; /* inline note */
                void Bar() {}
                /*
                 * Runs it.
                 */
                void Run() {}
            }
            """).ToDictionary(d => d.Name);

        Assert.Equal(("", 4), (defs["Bar"].Summary, defs["Bar"].FirstLine));
        Assert.Equal(("Runs it.", 5), (defs["Run"].Summary, defs["Run"].FirstLine));
        Assert.Equal(("File header", 1), (defs["Foo"].Summary, defs["Foo"].FirstLine));
    }

    [Fact]
    public void A_long_header_is_cut_with_a_mark()
    {
        var parameters = string.Join(", ", Enumerable.Range(1, 80).Select(n => $"int p{n}"));
        var signature = new CodeParser(Catalog.Named("csharp")!).Definitions($"class A {{ void F({parameters}) {{ }} }}")[1].Signature;

        Assert.Equal(Engine.DefinitionFinder.MaxSignature, signature.Length);
        Assert.EndsWith("…", signature, StringComparison.Ordinal);
        Assert.StartsWith("void F(int p1, int p2", signature, StringComparison.Ordinal);
    }
}
