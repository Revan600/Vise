using System.Text;
using Vise.Workspace;

namespace Vise.Snapshots.Tests;

/// <summary>The live folder as a run sees it while another run has its build's changes applied there.</summary>
public sealed class LiveFilesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-live-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void A_file_the_other_runs_changes_deleted_for_now_is_still_listed_with_its_original()
    {
        var live = Path.Combine(root, "live");
        Directory.CreateDirectory(live);
        File.WriteAllText(Path.Combine(live, "kept.cs"), "kept");
        var objects = new ObjectStore(Path.Combine(root, "objects"));
        var journal = new AppliedChanges(Path.Combine(root, "journal.json"), objects);
        // The other run deleted gone.cs for its build; the journal keeps what it was.
        journal.Write([new AppliedChange("gone.cs", objects.Put(Encoding.UTF8.GetBytes("original")), false)]);
        var tracker = new WorkingCopyTracker(live, WorkspacePaths.DefaultHidden, Path.Combine(root, "sources.bin"));

        var files = LiveFiles.Scan(tracker, _ => true, objects, journal);

        var gone = Assert.Single(files, f => f.Path == "gone.cs");
        Assert.Equal("original", Encoding.UTF8.GetString(gone.Read()));
        Assert.Contains(files, f => f.Path == "kept.cs");
    }
}
