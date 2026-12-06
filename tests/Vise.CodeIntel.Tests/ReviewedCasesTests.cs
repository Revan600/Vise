using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Tests;

/// <summary>Code that once broke the lexer or the definition rules: strings, numbers and declarations of each language.</summary>
public sealed class ReviewedCasesTests
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.BuiltIn();

    private static List<string> Defs(string file, string code) =>
        [.. new CodeParser(Catalog.ForFile(file)!).Definitions(code).Select(d => $"{d.Kind} {d.Qualified} {d.Line}")];

    private static List<string> Identifiers(string language, string code) =>
        [.. new Lexer(Catalog.Named(language)!).Tokenize(code).Where(t => t.Kind == TokenKind.Identifier).Select(t => code.Substring(t.Start, t.Length))];

    [Theory]
    [InlineData("rust", "for i in 0..len { }", "len")]
    [InlineData("ruby", "5.times { }", "times")]
    [InlineData("rust", "self.0.foo()", "foo")]
    [InlineData("cpp", "int y = 0x1e-x;", "x")]
    [InlineData("kotlin", "for (i in 0..<n) {}", "n")]
    public void A_number_does_not_swallow_the_name_after_it(string language, string code, string name) =>
        Assert.Contains(name, Identifiers(language, code));

    [Theory]
    [InlineData("csharp", "var s = $\"{\"{\"}\"; var after = 1;", "after")]
    [InlineData("javascript", "const s = `${ { a: 1 }.a }`; const after = 1;", "after")]
    [InlineData("ruby", "s = \"#{\"{\"}\"\nafter = 1", "after")]
    [InlineData("kotlin", "val s = \"${ mapOf(1 to \"}\") }\"; val after = 1", "after")]
    public void A_string_or_braces_inside_an_interpolation_hole_end_inside_it(string language, string code, string name) =>
        Assert.Contains(name, Identifiers(language, code));

    [Theory]
    [InlineData("kotlin", "val empty = \"\"\"\"\"\"\nval after = 1", "after")]
    [InlineData("java", "String s = \"\"\"\n  a \\\"\"\" b\n  \"\"\";\nint after = 1;", "after")]
    [InlineData("rust", "let c = '\"'; let after = 1;", "after")]
    [InlineData("rust", "let c = '{'; let after = 1;", "after")]
    [InlineData("rust", "let s = r##\"a \"# b\"##; let after = 1;", "after")]
    [InlineData("javascript", "const re = /[{\"]/g; const after = 1;", "after")]
    public void Literals_of_each_language_end_where_they_end(string language, string code, string name) =>
        Assert.Contains(name, Identifiers(language, code));

    [Fact]
    public void A_rust_lifetime_and_a_raw_identifier_are_no_strings() =>
        Assert.Contains("after", Identifiers("rust", "fn f<'a>(x: &'a str) { let r#type = 1; let after = 2; }"));

    [Fact]
    public void A_csharp_file_scoped_namespace_qualifies_what_follows() =>
        Assert.Equal(["namespace Shop.Pricing 1", "class Shop.Pricing.Cart 2", "method Shop.Pricing.Cart.Total 2"],
            Defs("a.cs", "namespace Shop.Pricing;\nclass Cart { int Total() => 1; }\n"));

    [Fact]
    public void Csharp_object_initialisers_add_no_fields_and_odd_members_are_found()
    {
        var defs = Defs("a.cs", """
            class Cart : System.IDisposable
            {
                Cart Make() { return new Cart { Count = 1 }; }
                void System.IDisposable.Dispose() { }
                public static Cart operator +(Cart a, Cart b) => a;
                ~Cart() { }
                int @class;
            }
            """);

        Assert.DoesNotContain(defs, d => d.Contains("Count", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("method Cart.System.IDisposable.Dispose", StringComparison.Ordinal) || d.StartsWith("method Cart.Dispose", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("method Cart.~Cart", StringComparison.Ordinal) || d.StartsWith("method Cart.Cart", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains("operator", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("field Cart.@class", StringComparison.Ordinal) || d.StartsWith("field Cart.class", StringComparison.Ordinal));
    }

    [Fact]
    public void Java_enum_members_are_methods_and_fields_not_constants()
    {
        var defs = Defs("Mode.java", """
            enum Mode {
                FAST, SLOW(2);
                private final int speed;
                Mode() { this(1); }
                Mode(int speed) { this.speed = speed; }
                int speed() { return speed; }
            }
            """);

        Assert.Contains("enumConstant Mode.FAST 2", defs);
        Assert.Contains("enumConstant Mode.SLOW 2", defs);
        Assert.Contains("field Mode.speed 3", defs);
        Assert.Contains("method Mode.speed 6", defs);
        Assert.DoesNotContain(defs, d => d.StartsWith("enumConstant Mode.speed", StringComparison.Ordinal) || d.StartsWith("enumConstant Mode.Mode", StringComparison.Ordinal));
    }

    [Fact]
    public void Go_groups_receivers_and_range_loops()
    {
        var defs = Defs("a.go", """
            package shop

            const (
                Limit = 10
                Rate  = 2
            )

            var (
                cache = map[string]int{}
            )

            type (
                Cart struct{ n int }
            )

            func (c *Cart) Total() int {
                for k, v := range cache {
                    _ = k + v
                }
                return c.n
            }

            func After() {}
            """);

        Assert.Contains(defs, d => d.StartsWith("const Limit", StringComparison.Ordinal) || d.StartsWith("constant Limit", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("var cache", StringComparison.Ordinal) || d.StartsWith("variable cache", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains(" Cart ", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("method Cart.Total", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("func After", StringComparison.Ordinal) || d.StartsWith("function After", StringComparison.Ordinal));
    }

    [Fact]
    public void Typescript_nested_generics_typed_arrows_and_names_that_are_keywords_elsewhere()
    {
        var defs = Defs("a.ts", """
            class Store {
                type: string = "x";
                items: Map<string, Array<number>> = new Map();
                get(id: string): number { return 1; }
                handle = (e: Event): void => {};
            }
            export const load = async (id: string): Promise<number> => { return 1; };
            function after() {}
            """);

        Assert.Contains(defs, d => d.StartsWith("property Store.type", StringComparison.Ordinal) || d.StartsWith("field Store.type", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("method Store.get", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains("Store.handle", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("function load", StringComparison.Ordinal));
        Assert.Contains("function after 8", defs);
    }

    [Fact]
    public void Rust_attributes_on_fields_and_variants_hide_nothing()
    {
        var defs = Defs("a.rs", """
            struct Order {
                #[serde(rename = "id")]
                pub id: u32,
                total: u32,
            }
            enum State {
                #[default]
                Open,
                Closed,
            }
            """);

        Assert.Contains(defs, d => d.Contains("Order.id", StringComparison.Ordinal) || d.Contains("Order::id", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains("State.Open", StringComparison.Ordinal) || d.Contains("State::Open", StringComparison.Ordinal));
    }

    [Fact]
    public void Ruby_end_as_a_method_or_symbol_and_one_line_bodies_keep_the_blocks()
    {
        var defs = Defs("a.rb", """
            class Range2
              def last
                r.end
              end
              def kind
                :end
              end
              def twice(x) = x * 2
              def label
                x = if ok then 1 else 2 end
                x
              end
              def after
              end
            end
            """);

        Assert.Contains(defs, d => d.StartsWith("method Range2::after", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains("twice", StringComparison.Ordinal));
    }

    [Fact]
    public void Cpp_brace_initialisers_attributes_and_function_types()
    {
        var defs = Defs("a.cpp", """
            template <typename T> using Vec = std::vector<T>;
            class Player {
                int level{0};
                std::function<void(int)> onHit;
                Player(int l) : level{l} {}
                __declspec(dllexport) void Save();
                __attribute__((noinline)) int Load();
            };
            void after() {}
            """);

        Assert.Contains(defs, d => d.Contains("Player::level", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains("Player::onHit", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains("Player::Save", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.Contains("Player::Load", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("function after", StringComparison.Ordinal));
    }

    [Fact]
    public void A_csharp_object_initialiser_in_a_field_names_no_fields_of_its_own()
    {
        var defs = Defs("a.cs", """
            class Shop
            {
                private Cart cart = new Cart { Count = 1, Owner = "x" };
                private static readonly Cart Empty = new() { Count = 0 };
                int After() => 1;
            }
            """);

        Assert.Equal(["class Shop 1", "field Shop.cart 3", "field Shop.Empty 4", "method Shop.After 5"], defs);
    }

    [Fact]
    public void A_cpp_template_alias_is_a_typedef_and_hides_nothing_after_it()
    {
        var defs = Defs("a.hpp", "template <typename T> using Vec = std::vector<T>;\nvoid after();\n");

        Assert.Contains(defs, d => d.StartsWith("typedef Vec", StringComparison.Ordinal));
        Assert.Contains(defs, d => d.StartsWith("prototype after", StringComparison.Ordinal));
    }
}
