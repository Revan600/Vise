using System.Text;
using Vise.Snapshots.Diff;
using Vise.Snapshots.Store;
using Vise.Workspace;

namespace Vise.Snapshots.Tests;

public sealed class WorkSessionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-session-").FullName;

    private string LiveRoot => Path.Combine(root, "live");

    public void Dispose() => Directory.Delete(root, recursive: true);

    private WorkSession Create()
    {
        Directory.CreateDirectory(LiveRoot);
        var objects = new ObjectStore(Path.Combine(root, "objects"));
        var overlay = new OverlayFiles(LiveRoot, new WorkspacePaths(WorkspacePaths.DefaultHidden), Path.Combine(root, "overlay"), objects);
        var session = new WorkSession(overlay, objects, new SnapshotStore(Path.Combine(root, "snapshots"), TimeProvider.System),
            [new TextDiffHandler(), new BinaryDiffHandler()]);
        session.EnsureBase();
        return session;
    }

    private void Live(string path, string content)
    {
        var full = Path.Combine(LiveRoot, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void Diff_shows_edits_new_and_deleted_files_against_the_base()
    {
        Live("a.txt", "one\n");
        Live("gone.txt", "bye\n");
        var session = Create();

        session.Files.Write("a.txt", Bytes("two\n"));
        session.Files.Write("dir/new.txt", Bytes("hello\n"));
        session.Files.Delete("gone.txt");
        var diff = session.Diff();

        Assert.Contains("-one\n+two\n", diff);
        Assert.Contains("--- /dev/null\n+++ b/dir/new.txt\n", diff);
        Assert.Contains("--- a/gone.txt\n+++ /dev/null\n", diff);
    }

    [Fact]
    public void A_snapshot_lists_what_changed_since_the_previous_one()
    {
        Live("a.txt", "one\n");
        Live("b.txt", "b\n");
        var session = Create();

        session.Files.Write("a.txt", Bytes("two\n"));
        var first = session.Snapshot("first");
        session.Files.Write("b.txt", Bytes("B\n"));
        var second = session.Snapshot("second");

        Assert.Equal(1, first.Id);
        Assert.Equal(["a.txt"], first.ChangedFiles);
        Assert.Equal(2, second.Id);
        Assert.Equal(["b.txt"], second.ChangedFiles);
    }

    [Fact]
    public void A_snapshot_of_nothing_new_is_refused()
    {
        Live("a.txt", "one\n");
        var session = Create();

        Assert.Throws<InvalidOperationException>(() => session.Snapshot("empty"));
        Assert.Null(session.SnapshotIfChanged("empty"));
    }

    [Fact]
    public void A_file_written_back_to_its_base_shows_up_in_the_next_snapshot()
    {
        Live("a.txt", "one\n");
        var session = Create();
        session.Files.Write("a.txt", Bytes("two\n"));
        session.Snapshot("change");

        session.Files.Write("a.txt", Bytes("one\n"));

        Assert.Equal(["a.txt"], session.Snapshot("revert").ChangedFiles);
        Assert.Equal("", session.Diff());
    }

    [Fact]
    public void Work_merges_onto_a_workspace_that_moved_meanwhile_or_names_the_conflict()
    {
        Live("merges.txt", "a\nb\nc\nd\ne\n");
        Live("clashes.txt", "x\n");
        var session = Create();
        session.Files.Write("merges.txt", Bytes("A\nb\nc\nd\ne\n"));
        session.Files.Write("clashes.txt", Bytes("ours\n"));

        Live("merges.txt", "a\nb\nc\nd\nE\n");
        Live("clashes.txt", "theirs\n");
        var merged = session.MergeOntoLatestBase();

        Assert.Equal(["clashes.txt"], merged.Conflicts);
        Assert.Equal("A\nb\nc\nd\nE\n", Encoding.UTF8.GetString(merged.Changes["merges.txt"]!));
    }

    [Fact]
    public void A_binary_file_is_reported_without_its_bytes()
    {
        Directory.CreateDirectory(LiveRoot);
        File.WriteAllBytes(Path.Combine(LiveRoot, "x.bin"), [1, 0, 2]);
        var session = Create();

        session.Files.Write("x.bin", [1, 0, 2, 3]);

        Assert.Contains("Binary files a/x.bin and b/x.bin differ (3 -> 4 bytes)", session.Diff());
    }
}
