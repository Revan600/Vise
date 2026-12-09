using System.Text;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

namespace Vise.CodeIntel.Tests;

public sealed class IndexTests : IDisposable
{
    private readonly string cache = Directory.CreateTempSubdirectory("vise-index-").FullName;
    private readonly IndexBuilder builder = new(LanguageCatalog.BuiltIn(), SourceText.Utf8Only);
    private int reads;

    public void Dispose() => Directory.Delete(cache, recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IndexStore Store() => new(cache, long.MaxValue);

    private List<SourceFile> Sources(params (string Path, string Text)[] files) =>
        [.. files.Select(f => new SourceFile(f.Path, Hash(f.Text), () =>
        {
            Interlocked.Increment(ref reads);
            return Encoding.UTF8.GetBytes(f.Text);
        }))];

    private static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static readonly (string, string)[] Tree =
    [
        ("a.py", "def alpha():\n    pass\n"), ("b.py", "class Beta:\n    def run(self):\n        alpha()\n"), ("notes.txt", "def not_code"),
    ];

    [Fact]
    public void The_same_files_are_answered_from_the_store_without_parsing()
    {
        var (first, built) = Store().GetOrBuild(Sources(Tree), builder, Token);
        var readsAfterBuild = reads;
        var (second, again) = Store().GetOrBuild(Sources(Tree), builder, Token);

        Assert.Equal(("built", 2, 0, 2), (built.Source, built.Files, built.Reused, built.Parsed));
        Assert.Equal(("cache", 0), (again.Source, again.Parsed));
        Assert.Equal(readsAfterBuild, reads);
        Assert.Equal(first.DefinitionCount, second.DefinitionCount);
        Assert.Equal("Beta.run", Assert.Single(second.Named("run")).Definition.Qualified);
    }

    [Fact]
    public void A_changed_file_is_the_only_one_parsed_for_a_new_set()
    {
        Store().GetOrBuild(Sources(Tree), builder, Token);
        reads = 0;

        var (index, stats) = Store().GetOrBuild(Sources([("a.py", "def alpha2():\n    pass\n"), Tree[1], Tree[2]]), builder, Token);

        Assert.Equal(("built", 1, 1), (stats.Source, stats.Reused, stats.Parsed));
        Assert.Equal(1, reads);
        Assert.Empty(index.Named("alpha"));
        Assert.Single(index.Named("alpha2"));
    }

    [Fact]
    public async Task Runs_asking_at_once_build_the_index_once()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Store().GetOrBuild(Sources(Tree), builder, Token).Stats, Token)));

        Assert.Single(results, r => r.Source == "built");
        Assert.Equal(2, reads);
    }

    [Fact]
    public void The_stored_form_reads_back_the_same()
    {
        var (index, _) = Store().GetOrBuild(Sources(Tree), builder, Token);
        using var stream = new MemoryStream();
        IndexFormat.Write(stream, index);
        stream.Position = 0;

        var back = IndexFormat.Read(stream)!;

        Assert.Equal(
            index.Files.SelectMany(f => f.Definitions.Select(d => $"{f.Path} {f.Hash} {d}")).Order(),
            back.Files.SelectMany(f => f.Definitions.Select(d => $"{f.Path} {f.Hash} {d}")).Order());
        Assert.Null(IndexFormat.Read(new MemoryStream("not an index"u8.ToArray())));
        Assert.Contains(back.Files.SelectMany(f => f.Definitions), d => d.Signature == "def alpha()");
    }

    [Fact]
    public void An_index_of_another_format_reads_as_nothing()
    {
        var (index, _) = Store().GetOrBuild(Sources(Tree), builder, Token);
        using var stream = new MemoryStream();
        IndexFormat.Write(stream, index);
        var bytes = stream.ToArray();
        var older = (byte[])bytes.Clone();
        BitConverter.TryWriteBytes(older.AsSpan(4, 4), BitConverter.ToInt32(bytes, 4) - 1);

        Assert.NotNull(IndexFormat.Read(new MemoryStream(bytes)));
        Assert.Null(IndexFormat.Read(new MemoryStream(older)));
    }

    [Fact]
    public void A_damaged_or_cut_index_reads_as_nothing()
    {
        var (index, _) = Store().GetOrBuild(Sources(Tree), builder, Token);
        using var stream = new MemoryStream();
        IndexFormat.Write(stream, index);
        var bytes = stream.ToArray();

        var flipped = (byte[])bytes.Clone();
        flipped[^5] ^= 0xFF;

        Assert.Null(IndexFormat.Read(new MemoryStream(flipped)));
        Assert.Null(IndexFormat.Read(new MemoryStream(bytes[..^10])));
    }

    [Fact]
    public void A_stored_index_open_for_reading_can_still_be_pruned()
    {
        var store = Path.Combine(cache, "pruned");
        new IndexStore(store, long.MaxValue).GetOrBuild(Sources(Tree), builder, Token);
        var file = Directory.GetFiles(store, "*.idx").Single();
        using var reading = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        var (_, built) = new IndexStore(store, 1).GetOrBuild(Sources(Tree[0]), builder, Token);

        Assert.Equal("built", built.Source);
        Assert.DoesNotContain(file, Directory.GetFiles(store, "*.idx"));
    }

    [Fact]
    public void The_work_s_changes_override_the_base()
    {
        var (baseIndex, _) = Store().GetOrBuild(Sources(Tree), builder, Token);
        var changed = new Dictionary<string, byte[]?>
        {
            ["a.py"] = Encoding.UTF8.GetBytes("def alpha_renamed():\n    pass\n"),
            ["c.py"] = Encoding.UTF8.GetBytes("def gamma():\n    Beta().run()\n"),
            ["b.py"] = null,
        };
        var code = new CodeIndex(() => baseIndex, () => changed, path => changed.TryGetValue(path, out var c) ? c : null, builder);

        Assert.Empty(code.Find("alpha"));
        Assert.Single(code.Find("alpha_renamed"));
        Assert.Empty(code.Find("Beta"));
        Assert.Equal("c.py", Assert.Single(code.Find("gamma")).File.Path);
    }

    [Fact]
    public void References_with_a_qualifier_come_first_and_marked_exact()
    {
        var files = new Dictionary<string, string>
        {
            ["shop.py"] = "class Cart:\n    def total(self):\n        return self.total\n\ndef total():\n    pass\n",
            ["use.py"] = "# total in a comment\nprint('total')\nx = Cart.total\ny = total()\n",
        };
        var (baseIndex, _) = Store().GetOrBuild(Sources([.. files.Select(f => (f.Key, f.Value))]), builder, Token);
        var code = new CodeIndex(() => baseIndex, () => new Dictionary<string, byte[]?>(), path => Encoding.UTF8.GetBytes(files[path]), builder);

        var refs = code.References("Cart.total", "", 50);

        Assert.Equal(
            ["shop.py:2 True", "shop.py:3 True", "use.py:3 True", "shop.py:5 False", "use.py:4 False"],
            refs.Select(r => $"{r.Path}:{r.Line} {r.Exact}"));
    }

    [Fact]
    public void A_file_locked_or_vanished_during_build_does_not_abort_indexing()
    {
        var (first, _) = Store().GetOrBuild(Sources(Tree), builder, Token);
        var updated = new List<SourceFile>
        {
            new("a.py", "changed-hash-locked", () => throw new IOException("locked by concurrent build")),
            new("new_vanished.py", "vanished-hash", () => throw new UnauthorizedAccessException("denied")),
            Sources(Tree[1])[0],
        };

        var (second, stats) = Store().GetOrBuild(updated, builder, Token);

        Assert.Equal("built", stats.Source);
        Assert.Single(second.Named("alpha"));
        Assert.Single(second.Named("run"));
        Assert.Null(second.File("new_vanished.py"));
        Assert.Equal(first.File("a.py")!.Hash, second.File("a.py")!.Hash);
    }

    [Fact]
    public void A_locked_cache_target_still_returns_the_built_index()
    {
        var store = Path.Combine(cache, "locked-target");
        Directory.CreateDirectory(store);
        var sources = Sources(Tree);
        var target = Path.Combine(store, IndexStore.KeyOf(sources, builder.Catalog) + ".idx");
        using var held = new FileStream(target, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

        var (index, stats) = new IndexStore(store, long.MaxValue).GetOrBuild(sources, builder, Token);

        Assert.Equal("built", stats.Source);
        Assert.Single(index.Named("alpha"));
        Assert.Single(index.Named("run"));
    }
}

/// <summary>
/// Timings on a real tree: <c>VISE_INDEX_TREE</c> names it, <c>VISE_INDEX_ENCODINGS</c> its fallback encodings; the line goes
/// to <c>VISE_INDEX_REPORT</c>.
/// </summary>
public sealed class IndexTimings
{
    [Fact(Explicit = true)]
    public void Cold_warm_and_one_change()
    {
        var tree = Environment.GetEnvironmentVariable("VISE_INDEX_TREE") ?? throw new InvalidOperationException("set VISE_INDEX_TREE");
        var encodings = (Environment.GetEnvironmentVariable("VISE_INDEX_ENCODINGS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var cache = Directory.CreateTempSubdirectory("vise-index-timing-").FullName;
        var builder = new IndexBuilder(LanguageCatalog.BuiltIn(), new SourceText(encodings));
        var token = TestContext.Current.CancellationToken;
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sources = Directory.EnumerateFiles(tree, "*", SearchOption.AllDirectories)
                .Select(f => (Full: f, Bytes: File.ReadAllBytes(f)))
                .Select(f => new SourceFile(Path.GetRelativePath(tree, f.Full).Replace('\\', '/'), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(f.Bytes)), () => f.Bytes))
                .ToList();
            var hashing = clock.Elapsed;
            var (_, cold) = new IndexStore(cache, long.MaxValue).GetOrBuild(sources, builder, token);
            var (warmIndex, warm) = new IndexStore(cache, long.MaxValue).GetOrBuild(sources, builder, token);
            var changed = sources.ToList();
            var first = changed.FindIndex(s => builder.Catalog.ForFile(s.Path) is not null);
            changed[first] = changed[first] with { Hash = "changed", Read = () => "int changed_by_test() { return 0; }\n"u8.ToArray() };
            var (_, incremental) = new IndexStore(cache, long.MaxValue).GetOrBuild(changed, builder, token);
            var size = new DirectoryInfo(cache).EnumerateFiles().Sum(f => f.Length);
            File.AppendAllText(Environment.GetEnvironmentVariable("VISE_INDEX_REPORT") ?? Path.Combine(Path.GetTempPath(), "vise-index-timing.txt"),
                $"{tree}: files {cold.Files}, definitions {warmIndex.DefinitionCount}; reading and hashing {hashing.TotalSeconds:0.0} s; "
                + $"cold {cold.Elapsed.TotalSeconds:0.00} s; warm {warm.Elapsed.TotalSeconds:0.00} s; one change {incremental.Elapsed.TotalSeconds:0.00} s "
                + $"({incremental.Reused} reused, {incremental.Parsed} parsed); stored {size / 1024 / 1024} MB for 2 indexes\n");
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }
    }
}
