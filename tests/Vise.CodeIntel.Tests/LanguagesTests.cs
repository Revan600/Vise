using Vise.CodeIntel.Languages;

namespace Vise.CodeIntel.Tests;

public sealed class LanguagesTests
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.BuiltIn();

    private static List<string> Defs(string file, string code) =>
        [.. new CodeParser(Catalog.ForFile(file)!).Definitions(code).Select(d => $"{d.Kind} {d.Qualified} {d.Line}")];

    [Fact]
    public void Java()
    {
        Assert.Equal(
            ["package shop.pricing 1", "class Prices 3", "field Prices.RATE 4", "field Prices.count 5", "method Prices.Prices 6",
             "method Prices.total 8", "enum Prices.Mode 11", "enumConstant Prices.Mode.FAST 11", "enumConstant Prices.Mode.SLOW 11"],
            Defs("Prices.java", """
                package shop.pricing;

                public final class Prices {
                    private static final double RATE = 0.1;
                    private int count;
                    public Prices(int count) { this.count = count; }
                    @SuppressWarnings("unused")
                    public double total(int[] items) { int s = sum(items); return s * RATE; }
                    @Override
                    public String toString() { return "x"; }
                    enum Mode { FAST, SLOW(2) }
                }
                """).Where(d => !d.Contains("toString", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_csharp_brace_in_a_plain_or_verbatim_string_opens_no_hole()
    {
        Assert.Equal(
            ["class Cart 1", "method Cart.Open 3", "method Cart.Hole 4", "method Cart.Verbatim 5", "method Cart.Total 6"],
            Defs("Cart.cs", """
                class Cart
                {
                    string Open() => "{";
                    string Hole(int n) => $"{n} and {{";
                    string Verbatim() => @"{ ""quoted"" ";
                    int Total() => 1;
                }
                """));
    }

    [Fact]
    public void Kotlin_statements_end_at_line_ends()
    {
        Assert.Equal(
            ["package shop 1", "property LIMIT 3", "class Cart 5", "property Cart.items 6", "method Cart.total 7", "object Registry 12",
             "function main 14"],
            Defs("Cart.kt", """
                package shop

                val LIMIT = 10

                data class Cart(val owner: String) {
                    val items = mutableListOf<Int>()
                    fun total(): Int {
                        val sum = items.sum()
                        return sum
                    }
                }
                object Registry

                fun main() {
                    println(Cart("a").total())
                }
                """));
    }

    [Fact]
    public void Go_composite_literals_are_values()
    {
        Assert.Equal(
            ["package shop 1", "struct Cart 3", "member Cart.Owner 4", "member Cart.A 5", "member Cart.B 5", "interface Pricer 8",
             "methodSpec Pricer.Total 9", "method Cart.Total 12", "var Default 17", "func main 19"],
            Defs("cart.go", """
                package shop

                type Cart struct {
                    Owner string
                    A, B  int
                }

                type Pricer interface {
                    Total() int
                }

                func (c *Cart) Total() int {
                    x := Cart{Owner: "a"}
                    return c.A + x.B
                }

                var Default = Cart{A: 1}

                func main() {
                }
                """));
    }

    [Fact]
    public void Rust()
    {
        Assert.Equal(
            ["struct Cart 2", "field Cart::owner 3", "field Cart::items 4", "enum Mode 7", "enumerator Mode::Fast 8", "enumerator Mode::Slow 9",
             "implementation Cart 12", "method Cart::total 13", "function main 18", "constant LIMIT 22"],
            Defs("cart.rs", """
                #[derive(Debug)]
                pub struct Cart {
                    pub owner: String,
                    items: Vec<u32>,
                }

                enum Mode {
                    Fast,
                    Slow(u8),
                }

                impl Cart {
                    pub fn total(&self) -> u32 {
                        self.items.iter().sum()
                    }
                }

                fn main() {
                    let c = Cart { owner: "a".into(), items: vec![] };
                }

                const LIMIT: u32 = 10;
                """));
    }

    [Fact]
    public void JavaScript_with_line_ends_and_object_literals()
    {
        Assert.Equal(
            ["constant LIMIT 1", "class Cart 3", "field Cart.items 4", "method Cart.total 5", "function sum 10", "function double 14",
             "constant config 16"],
            Defs("cart.js", """
                export const LIMIT = 10

                class Cart extends Base {
                  items = []
                  total() {
                    return sum(this.items)
                  }
                }

                function sum(list) {
                  return list.reduce((a, b) => a + b, 0)
                }

                const double = (x) => { return x * 2 }

                const config = {
                  run() { return 1 },
                }
                """));
    }

    [Fact]
    public void TypeScript_extends_JavaScript()
    {
        Assert.Equal(
            ["interface Priced 1", "property Priced.price 2", "method Priced.total 3", "alias Id 6", "enum Mode 8", "enumerator Mode.Fast 8",
             "enumerator Mode.Slow 8", "class Cart 10", "property Cart.items 11", "method Cart.add 12", "function sum 15"],
            Defs("cart.ts", """
                interface Priced {
                  price?: number
                  total(): number
                }

                type Id = string | number

                enum Mode { Fast, Slow }

                class Cart implements Priced {
                  private readonly items: number[] = []
                  add<T>(x: T): void { this.items.push(1) }
                }

                function sum<T>(list: T[]): number { return 0 }
                """));
    }

    [Fact]
    public void Php()
    {
        Assert.Equal(
            ["namespace Shop\\Pricing 2", "class Cart 4", "constant Cart::LIMIT 5", "property Cart::$items 6", "method Cart::total 7",
             "function helper 12"],
            Defs("Cart.php", """
                <?php
                namespace Shop\Pricing;

                class Cart extends Base {
                    const LIMIT = 10;
                    private array $items = [];
                    public function total(): int {
                        return array_sum($this->items);
                    }
                }

                function helper($x) { return $x; }
                """));
    }

    [Fact]
    public void Ruby_blocks_close_with_end()
    {
        Assert.Equal(
            ["module Shop 1", "constant Shop::LIMIT 2", "class Shop::Cart 4", "method Shop::Cart::total 5", "singletonMethod Shop::Cart::build 11",
             "method helper 16"],
            Defs("cart.rb", """
                module Shop
                  LIMIT = 10

                  class Cart < Base
                    def total
                      items.each do |i|
                        sum += i if i > 0
                      end
                    end

                    def self.build
                      new
                    end
                  end
                end
                def helper; end
                """));
    }

    [Fact]
    public void Lua()
    {
        Assert.Equal(
            ["function M.total 3", "function helper 10", "function M.build 14"],
            Defs("cart.lua", """
                local M = {}

                function M.total(items)
                  local sum = 0
                  for _, v in ipairs(items) do
                    if v > 0 then sum = sum + v elseif v < 0 then sum = sum - v end
                  end
                  return sum
                end
                local function helper() end
                --[[ function hidden() end
                ]]

                M.build = function() return M end
                return M
                """));
    }
}
