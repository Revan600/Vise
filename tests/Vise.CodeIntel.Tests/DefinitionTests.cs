using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Tests;

public sealed class DefinitionTests
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.BuiltIn();

    private static List<string> Defs(string language, string code) =>
        [.. new CodeParser(Catalog.Named(language)!).Definitions(code).Select(d => $"{d.Kind} {d.Qualified} {d.Line}-{d.EndLine}")];

    [Fact]
    public void Cpp_namespaces_classes_and_qualified_functions()
    {
        var defs = Defs("cpp", """
            #define MAX_LEVEL 150
            namespace game {
            class Player : public Unit {
            public:
                int level;
                unsigned int exp[4];
                Player(int id);
                virtual ~Player();
                int Attack(Unit* target) const;
            };
            }
            int game::Player::Attack(Unit* target) const
            {
                if (target) { return 1; }
                Helper(target);
                return 0;
            }
            """);

        Assert.Equal(
        [
            "macro MAX_LEVEL 1-1", "namespace game 2-11", "class game::Player 3-10", "member game::Player::level 5-5",
            "member game::Player::exp 6-6", "prototype game::Player::Player 7-7", "prototype game::Player::~Player 8-8",
            "prototype game::Player::Attack 9-9", "function game::Player::Attack 12-17",
        ], defs);
    }

    [Fact]
    public void Cpp_enums_typedefs_and_globals()
    {
        var defs = Defs("cpp", """
            enum Color { RED, GREEN = 2, BLUE };
            typedef enum { A_ONE, A_TWO } Kind;
            typedef unsigned long DWORD;
            typedef int (*Handler)(int code);
            static int counter = 0;
            const char* names[3];
            extern int imported;
            int main(int argc, char** argv) { return Run(argc); }
            """);

        Assert.Equal(
        [
            "enum Color 1-1", "enumerator Color::RED 1-1", "enumerator Color::GREEN 1-1", "enumerator Color::BLUE 1-1",
            "enumerator A_ONE 2-2", "enumerator A_TWO 2-2", "typedef Kind 2-2", "typedef DWORD 3-3", "typedef Handler 4-4", "variable counter 5-5",
            "variable names 6-6", "function main 8-8",
        ], defs);
    }

    [Fact]
    public void Only_the_first_branch_of_a_conditional_shapes_blocks()
    {
        var defs = Defs("cpp", """
            #ifdef WIDE
            void Print(const wchar_t* s) {
            #else
            void Print(const char* s) {
            #endif
                Write(s);
            }
            void After() {}
            """);

        Assert.Equal(["function Print 2-7", "function Print 4-4", "function After 8-8"], defs);
    }

    [Fact]
    public void Calls_and_initialisers_are_not_definitions()
    {
        var defs = Defs("cpp", """
            void Run() {
                int x = Compute(1);
                obj.Update(x);
                ptr->Flush();
                if (Ready(x)) Go(x);
                for (int i = 0; i < 3; i++) { Step(i); }
                auto f = [](int a) { return a; };
            }
            """);

        Assert.Equal(["function Run 1-8"], defs);
    }

    [Fact]
    public void CSharp_types_members_and_lambdas()
    {
        var defs = Defs("csharp", """
            namespace Shop.Pricing;
            public sealed class Prices<T> : IPrices where T : class
            {
                private readonly int count = 3;
                public event Action? Changed;
                public int Total { get; set; } = 5;
                public int Twice => Total * 2;
                [Obsolete("old")]
                public int Sum(int a, int b) => a + b;
                public Prices(int seed) : base() { var f = (int x) => x + seed; Use(f); }
                public enum Mode { Fast, Slow }
            }
            public record Item(string Name, decimal Price);
            public delegate void Handler(int code);
            """);

        Assert.Equal(
        [
            "namespace Shop.Pricing 1-1", "class Shop.Pricing.Prices 2-12", "field Shop.Pricing.Prices.count 4-4", "event Shop.Pricing.Prices.Changed 5-5",
            "property Shop.Pricing.Prices.Total 6-6", "property Shop.Pricing.Prices.Twice 7-7", "method Shop.Pricing.Prices.Sum 9-9",
            "method Shop.Pricing.Prices.Prices 10-10", "enum Shop.Pricing.Prices.Mode 11-11", "enumerator Shop.Pricing.Prices.Mode.Fast 11-11",
            "enumerator Shop.Pricing.Prices.Mode.Slow 11-11", "record Shop.Pricing.Item 13-13", "delegate Shop.Pricing.Handler 14-14",
        ], defs);
    }

    [Fact]
    public void CSharp_strings_hide_braces()
    {
        var defs = Defs("csharp", """"
            class A
            {
                string s = $"{{literal}} {Value} \" }}";
                string raw = """ { not a block """;
                string verbatim = @"C:\path\" + "x";
                void After() { }
            }
            """");

        Assert.Equal(["class A 1-7", "field A.s 3-3", "field A.raw 4-4", "field A.verbatim 5-5", "method A.After 6-6"], defs);
    }

    [Fact]
    public void Python_indentation_gives_scopes()
    {
        var defs = Defs("python", """
            LIMIT = 10


            class Cart:
                rate: float = 0.1

                def total(self, items):
                    def inner(x):
                        return x
                    return sum(inner(i) for i in items)

                async def fetch(self):
                    text = '''
            def not_a_function():
            '''
                    return text


            def main():
                Cart().total([1])
            """);

        Assert.Equal(
        [
            "variable LIMIT 1-1", "class Cart 4-16", "variable Cart.rate 5-5", "member Cart.total 7-10", "function Cart.total.inner 8-9",
            "member Cart.fetch 12-16", "function main 19-20",
        ], defs);
    }

    [Fact]
    public void CSharp_fields_of_every_shape()
    {
        var defs = Defs("csharp", """
            [StructLayout(LayoutKind.Explicit)]
            public struct Packet
            {
                [FieldOffset(2)] public byte Action;
                public Vector3 AbsVelocity;
                public const int Bag = 0, Equipment = 1;
                private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);
                public readonly Dictionary<int, (int Failures, DateTimeOffset Until)> Items = new();
            }
            """);

        Assert.Equal(
        [
            "struct Packet 2-9", "field Packet.Action 4-4", "field Packet.AbsVelocity 5-5", "field Packet.Bag 6-6", "field Packet.Equipment 6-6",
            "field Packet.Wait 7-7", "field Packet.Items 8-8",
        ], defs);
    }
}
