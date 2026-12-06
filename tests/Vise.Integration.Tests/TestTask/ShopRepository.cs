using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Vise.TestSupport;

namespace Vise.Integration.Tests.TestTask;

/// <summary>
/// The test task: a Python shop of a few hundred files in a git repository, where an order of exactly
/// <see cref="BulkQuantity"/> items misses the bulk discount its rule promises. Tests run with the line runner of the
/// python fixture.
/// </summary>
public sealed class ShopRepository : IDisposable
{
    public const int CatalogItems = 300;
    public const int BulkQuantity = 10;
    public const string DefectiveFile = "shop/pricing/discount.py";
    public const string Defect = "quantity > BULK_QUANTITY";
    public const string Fix = "quantity >= BULK_QUANTITY";

    private ShopRepository()
    {
    }

    public GitRepo Repo { get; } = new();

    public string Root => Repo.Root;

    public static string Brief =>
        $"""
        # Bulk discount misses orders of exactly {BulkQuantity}

        The shop's rule (`shop/pricing/discount.py`, module docstring): an order of {BulkQuantity} or more items of one
        kind gets the bulk rate off. Customers report that an order of exactly {BulkQuantity} pays full price.

        Find the cause, fix it, and show with `run_tests` that the discount tests pass. Do not change the tests.
        """;

    /// <summary>The interpreter this machine runs Python with, or null without one.</summary>
    public static string? LocalPython { get; } = FindPython();

    /// <summary>Writes the shop and commits it with <c>.vise/vise.json</c> from <paramref name="config"/>.</summary>
    public static ShopRepository Create(JsonObject config, IReadOnlyDictionary<string, string>? extraFiles = null)
    {
        var shop = new ShopRepository();
        foreach (var (path, content) in Files())
        {
            shop.Write(path, content);
        }

        foreach (var (path, content) in extraFiles ?? new Dictionary<string, string>())
        {
            shop.Write(path, content);
        }

        shop.Write(".vise/vise.json", config.ToJsonString(new() { WriteIndented = true }));
        shop.Write("brief.md", Brief);
        return shop;
    }

    /// <summary>The tests block of <c>.vise/vise.json</c> for an interpreter name.</summary>
    public static JsonObject Tests(string python) => new()
    {
        ["command"] = $"{python} run_tests.py {{selection}}",
        ["selection"] = new JsonObject { ["separator"] = " " },
        ["results"] = new JsonObject { ["format"] = "lines" },
        ["files"] = new JsonArray("tests/**"),
        ["timeoutMinutes"] = 5,
    };

    /// <summary>Every file of the shop except Vise's own, for seeding a remote build area.</summary>
    public IEnumerable<(string Path, byte[] Content)> SourceFiles() =>
        Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            .Where(p => !p.StartsWith(".git/", StringComparison.Ordinal) && !p.StartsWith(".vise/", StringComparison.Ordinal))
            .Select(p => (p, File.ReadAllBytes(Path.Combine(Root, p))));

    public void Dispose() => Repo.Dispose();

    private void Write(string path, string content)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content.ReplaceLineEndings("\n"));
    }

    private static IEnumerable<(string Path, string Content)> Files()
    {
        yield return ("run_tests.py", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "run_tests.py")));
        yield return ("shop/__init__.py", "");
        yield return ("shop/catalog/__init__.py", "");
        for (var i = 1; i <= CatalogItems; i++)
        {
            var id = i.ToString("000", CultureInfo.InvariantCulture);
            yield return ($"shop/catalog/item_{id}.py",
                $"\"\"\"Catalog entry {id}.\"\"\"\nNAME = \"item-{id}\"\nPRICE = {(i * 37 % 97) + 1}\n\n\ndef price(quantity):\n    return PRICE * quantity\n");
        }

        yield return ("shop/pricing/__init__.py", "");
        yield return (DefectiveFile,
            $"\"\"\"Bulk discounts: an order of BULK_QUANTITY or more items of one kind gets BULK_RATE off.\"\"\"\nBULK_QUANTITY = {BulkQuantity}\nBULK_RATE = 0.1\n\n\ndef bulk_discount(quantity):\n    return BULK_RATE if {Defect} else 0.0\n");
        yield return ("shop/pricing/order.py",
            "from shop.pricing.discount import bulk_discount\n\n\ndef total(unit_price, quantity):\n    return round(unit_price * quantity * (1 - bulk_discount(quantity)), 2)\n");
        yield return ("tests/test_discount.py",
            $$"""
            import unittest

            from shop.pricing.discount import bulk_discount
            from shop.pricing.order import total


            class DiscountTests(unittest.TestCase):
                def test_one_item_less_pays_full_price(self):
                    self.assertEqual(0.0, bulk_discount({{BulkQuantity - 1}}))

                def test_the_bulk_quantity_gets_the_discount(self):
                    self.assertEqual(0.1, bulk_discount({{BulkQuantity}}))

                def test_order_total_at_the_bulk_quantity(self):
                    self.assertEqual({{BulkQuantity * 2 * 0.9}}, total(2.0, {{BulkQuantity}}))

            """);
        yield return ("tests/test_catalog.py",
            $$"""
            import importlib
            import unittest


            class CatalogTests(unittest.TestCase):
                def test_every_item_has_a_positive_price(self):
                    for i in range(1, {{CatalogItems + 1}}):
                        item = importlib.import_module(f"shop.catalog.item_{i:03d}")
                        self.assertGreater(item.price(1), 0, item.NAME)

            """);
    }

    private static string? FindPython()
    {
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "python", "python3" } : ["python3", "python"])
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(name, "--version") { RedirectStandardOutput = true, RedirectStandardError = true });
                process!.WaitForExit(10_000);
                if (process.ExitCode == 0)
                {
                    return name;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        return null;
    }
}
