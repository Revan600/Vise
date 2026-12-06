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

    private ExternalTrees Files()
    {
        var paths = new WorkspacePaths(WorkspacePaths.DefaultHidden);
        return new ExternalTrees(new DirectoryFiles(work.Root, paths), new Dictionary<string, IWorkspaceFiles> { ["server"] = new DirectoryFiles(server.Root, paths) });
    }

    [Fact]
    public void A_tree_reads_under_its_mount_and_stays_out_of_the_workspace_listing()
    {
        work.With("src/a.cs", "a");
        server.With("gs/npc.cpp", "npc").With("gs/obj/skip.o", "x");
        var files = Files();

        Assert.Equal("npc", System.Text.Encoding.UTF8.GetString(files.Read("ext/server/gs/npc.cpp")));
        Assert.True(files.FileExists("ext/server/gs/npc.cpp"));
        Assert.False(files.FileExists("ext/other/gs/npc.cpp"));
        Assert.True(files.DirectoryExists("ext/server"));
        Assert.Equal(["src/a.cs"], files.Files(""));
        Assert.Equal(["ext/server/gs/npc.cpp"], files.Files("ext/server"));
        Assert.Equal(["ext/server/gs/npc.cpp"], files.Files("ext"));
    }

    [Fact]
    public void A_tree_is_read_only()
    {
        server.With("gs/npc.cpp", "npc");
        var files = Files();

        Assert.Contains("read-only", Assert.Throws<ToolInputException>(() => files.Write("ext/server/gs/npc.cpp", [1])).Message);
        Assert.Throws<ToolInputException>(() => files.Delete("ext/server/gs/npc.cpp"));
        files.Write("src/b.cs", "b"u8.ToArray());
        Assert.True(File.Exists(Path.Combine(work.Root, "src/b.cs")));
    }
}
