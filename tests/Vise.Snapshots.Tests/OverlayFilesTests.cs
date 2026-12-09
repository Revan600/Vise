using System.Text;
using Vise.Workspace;

namespace Vise.Snapshots.Tests;

public sealed class OverlayFilesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-overlay-").FullName;

    private string LiveRoot => Path.Combine(root, "live");

    public void Dispose() => Directory.Delete(root, recursive: true);

    private void Live(string path, string content)
    {
        var full = Path.Combine(LiveRoot, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private OverlayFiles Overlay() =>
        new(LiveRoot, new WorkspacePaths(WorkspacePaths.DefaultHidden), Path.Combine(root, "overlay"), new ObjectStore(Path.Combine(root, "objects")));

    private static string Text(OverlayFiles files, string path) => Encoding.UTF8.GetString(files.Read(path));

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void Reads_fall_through_to_the_live_folder_and_writes_stay_in_the_layer()
    {
        Live("a.txt", "live");
        var overlay = Overlay();

        overlay.Write("a.txt", Bytes("mine"));

        Assert.Equal("mine", Text(overlay, "a.txt"));
        Assert.Equal("live", File.ReadAllText(Path.Combine(LiveRoot, "a.txt")));
    }

    [Fact]
    public void A_deleted_file_is_gone_from_the_layer_but_not_from_the_folder()
    {
        Live("a.txt", "live");
        Live("b.txt", "b");
        var overlay = Overlay();

        overlay.Delete("a.txt");

        Assert.False(overlay.FileExists("a.txt"));
        Assert.Equal(["b.txt"], overlay.Files(""));
        Assert.True(File.Exists(Path.Combine(LiveRoot, "a.txt")));
        Assert.Throws<FileNotFoundException>(() => overlay.Read("a.txt"));
    }

    [Fact]
    public void Listing_merges_new_files_with_the_folder()
    {
        Live("src/a.cs", "a");
        var overlay = Overlay();

        overlay.Write("src/new.cs", Bytes("n"));

        Assert.Equal(["src/a.cs", "src/new.cs"], overlay.Files("src").Order());
    }

    [Fact]
    public void Changes_list_edits_new_files_and_deletions_but_not_a_file_written_back_to_its_base()
    {
        Live("edited.txt", "old");
        Live("deleted.txt", "x");
        Live("same.txt", "same");
        var overlay = Overlay();

        overlay.Write("edited.txt", Bytes("new"));
        overlay.Write("added.txt", Bytes("added"));
        overlay.Delete("deleted.txt");
        overlay.Write("same.txt", Bytes("changed"));
        overlay.Write("same.txt", Bytes("same"));
        var changes = overlay.Changes();

        Assert.Equal(["added.txt", "deleted.txt", "edited.txt"], changes.Keys);
        Assert.Null(changes["deleted.txt"]);
        Assert.Null(overlay.BaseHashes["added.txt"]);
    }

    [Fact]
    public void The_layer_survives_a_new_instance()
    {
        Live("a.txt", "live");
        Overlay().Write("a.txt", Bytes("mine"));

        Assert.Equal("mine", Text(Overlay(), "a.txt"));
        Assert.Single(Overlay().Changes());
    }

    [Fact]
    public void Drift_names_changed_files_the_folder_changed_under_the_agent()
    {
        Live("a.txt", "v1");
        Live("b.txt", "b");
        var overlay = Overlay();
        overlay.Write("a.txt", Bytes("mine"));
        overlay.Write("b.txt", Bytes("mine too"));

        Live("a.txt", "v2");

        Assert.Equal(["a.txt"], overlay.BaseDrift());
    }

    [Fact]
    public void A_write_that_fails_leaves_its_base_on_record()
    {
        Live("a.txt", "v1");
        var overlay = Overlay();
        // A folder where the layer's file would go makes the write fail after the base is kept.
        Directory.CreateDirectory(Path.Combine(root, "overlay", "files", "a.txt"));

        Assert.ThrowsAny<Exception>(() => overlay.Write("a.txt", Bytes("v2")));

        Assert.Contains("a.txt", Overlay().BaseHashes.Keys);
    }

    [Fact]
    public void A_case_only_rename_in_the_layer_is_a_deletion_and_a_new_file()
    {
        Live("pricing.cs", "class Pricing {}");
        var overlay = Overlay();

        overlay.Delete("pricing.cs");
        overlay.Write("Pricing.cs", Bytes("class Pricing {}"));

        var changes = overlay.Changes();
        Assert.Null(changes["pricing.cs"]);
        Assert.NotNull(changes["Pricing.cs"]);
        Assert.Equal(["Pricing.cs"], overlay.Files(""));
        Assert.False(overlay.FileExists("pricing.cs"));
    }

    [Fact]
    public void Restore_clears_drift_and_reads_the_moved_workspace_version()
    {
        Live("a.txt", "v1");
        var overlay = Overlay();
        overlay.Write("a.txt", Bytes("mine"));
        Live("a.txt", "v2");

        Assert.True(overlay.Restore("a.txt"));

        Assert.Equal("v2", Text(overlay, "a.txt"));
        Assert.Empty(overlay.BaseDrift());
        Assert.Equal(1, overlay.BaseEpoch);
    }
}
