using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.TestSupport;
using Vise.Workspace;

namespace Vise.Snapshots.Tests;

public sealed class ExternalTreesTests : IDisposable
{
    private readonly TempWorkspace work = new();
    private readonly TempWorkspace server = new();

    public void Dispose()
    {
        work.Dispose();
        server.Dispose();
    }

    private ExternalTrees Files(string mount = "third_party/server")
    {
        var paths = new WorkspacePaths(WorkspacePaths.DefaultHidden);
        return new ExternalTrees(new DirectoryFiles(work.Root, paths), new Dictionary<string, IWorkspaceFiles> { [mount] = new DirectoryFiles(server.Root, paths) });
    }

    [Fact]
    public void A_tree_reads_at_its_workspace_mount_and_stays_out_of_the_root_listing()
    {
        work.With("src/a.cs", "a").With("third_party/local.txt", "local");
        server.With("gs/npc.cpp", "npc").With("gs/obj/skip.o", "x");
        var files = Files();

        Assert.Equal("npc", System.Text.Encoding.UTF8.GetString(files.Read("third_party/server/gs/npc.cpp")));
        Assert.True(files.FileExists("third_party/server/gs/npc.cpp"));
        Assert.False(files.FileExists("third_party/other/gs/npc.cpp"));
        Assert.True(files.DirectoryExists("third_party"));
        Assert.True(files.DirectoryExists("third_party/server"));
        Assert.True(files.DirectoryExists("third_party/server/gs"));
        Assert.Equal(["src/a.cs", "third_party/local.txt"], files.Files("").Order(StringComparer.Ordinal));
        Assert.Equal(["third_party/server/gs/npc.cpp"], files.Files("third_party/server"));
        Assert.Equal(["third_party/local.txt", "third_party/server/gs/npc.cpp"], files.Files("third_party").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_mount_overlays_its_subtree_without_leaking_shadowed_workspace_files()
    {
        work.With("third_party/server/old.cpp", "old").With("third_party/sibling.txt", "keep");
        server.With("new.cpp", "new");
        var files = Files();

        Assert.False(files.FileExists("third_party/server/old.cpp"));
        Assert.True(files.FileExists("third_party/server/new.cpp"));
        Assert.Equal(["third_party/sibling.txt"], files.Files(""));
        Assert.Equal(["third_party/server/new.cpp"], files.Files("third_party/server"));
    }

    [Fact]
    public void A_tree_is_read_only()
    {
        server.With("gs/npc.cpp", "npc");
        var files = Files();

        Assert.Contains("read-only", Assert.Throws<ToolInputException>(() => files.Write("third_party/server/gs/npc.cpp", [1])).Message);
        Assert.Throws<ToolInputException>(() => files.Delete("third_party/server/gs/npc.cpp"));
        files.Write("src/b.cs", "b"u8.ToArray());
        Assert.True(File.Exists(Path.Combine(work.Root, "src/b.cs")));
    }

    [Theory]
    [InlineData("third_party/blink/", true, "third_party/blink")]
    [InlineData(@"vendor\engine\", true, "vendor/engine")]
    [InlineData("blink", true, "blink")]
    [InlineData("", false, "")]
    [InlineData("/", false, "")]
    [InlineData("/abs/path", false, "")]
    [InlineData("a/../b", false, "")]
    [InlineData("a/./b", false, "")]
    [InlineData("C:/blink", false, "")]
    [InlineData(".git/hooks", false, "")]
    [InlineData("src/.vise/x", false, "")]
    [InlineData("third_party//blink", false, "")]
    public void TreeMount_validates_and_normalizes_workspace_relative_mount_paths(string raw, bool ok, string expected)
    {
        var actual = TreeMount.TryNormalize(raw, out var normalized, out var error);

        Assert.Equal(ok, actual);
        Assert.Equal(expected, normalized);
        Assert.Equal(!ok, error is not null);
    }

    [Theory]
    [InlineData("third_party/blink", "third_party/blink", true)]
    [InlineData("third_party/blink", "third_party/blink/core", true)]
    [InlineData("third_party/blink/core", "third_party/blink", true)]
    [InlineData("third_party/blink", "third_party/blink2", false)]
    [InlineData("third_party/blink", "third_party/v8", false)]
    public void TreeMount_detects_overlapping_mounts(string first, string second, bool overlaps) =>
        Assert.Equal(overlaps, TreeMount.Overlaps(first, second));
}
