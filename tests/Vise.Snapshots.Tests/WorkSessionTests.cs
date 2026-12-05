using Vise.Abstractions.Work;
using Vise.Snapshots.Diff;
using Vise.Snapshots.Store;
using Vise.Workspace;

namespace Vise.Snapshots.Tests;

public sealed class WorkSessionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-session-").FullName;

    private string Work => Path.Combine(root, "work");

    public void Dispose() => Directory.Delete(root, recursive: true);

    private WorkSession Create()
    {
        Directory.CreateDirectory(Work);
        var tracker = new WorkingCopyTracker(Work, [".git"], Path.Combine(root, "state", "tracker.json"));
        return new WorkSession(tracker, new ObjectStore(Path.Combine(root, "objects")), new SnapshotStore(Path.Combine(root, "snapshots"), TimeProvider.System),
            [new TextDiffHandler(), new BinaryDiffHandler()]);
    }

    private void Write(string path, string content)
    {
        var full = Path.Combine(Work, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public void Diff_shows_edits_new_and_deleted_files_against_the_base()
    {
        var session = Create();
        Write("a.txt", "one\n");
        Write("gone.txt", "bye\n");
        session.CreateBase("base");

        Write("a.txt", "two\n");
        Write("dir/new.txt", "hello\n");
        File.Delete(Path.Combine(Work, "gone.txt"));
        var diff = session.Diff();

        Assert.Contains("-one\n+two\n", diff);
        Assert.Contains("--- /dev/null\n+++ b/dir/new.txt\n", diff);
        Assert.Contains("--- a/gone.txt\n+++ /dev/null\n", diff);
    }

    [Fact]
    public void A_snapshot_lists_what_changed_since_the_previous_one()
    {
        var session = Create();
        Write("a.txt", "one\n");
        Write("b.txt", "b\n");
        session.CreateBase("base");

        Write("a.txt", "two\n");
        var first = session.Snapshot("first");
        Write("b.txt", "B\n");
        var second = session.Snapshot("second");

        Assert.Equal(1, first.Id);
        Assert.Equal(["a.txt"], first.ChangedFiles);
        Assert.Equal(2, second.Id);
        Assert.Equal(["b.txt"], second.ChangedFiles);
    }

    [Fact]
    public void A_snapshot_of_nothing_new_is_refused()
    {
        var session = Create();
        Write("a.txt", "one\n");
        session.CreateBase("base");

        Assert.Throws<InvalidOperationException>(() => session.Snapshot("empty"));
        Assert.Null(session.SnapshotIfChanged("empty"));
    }

    [Fact]
    public void A_binary_file_is_reported_without_its_bytes()
    {
        var session = Create();
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Work).FullName, "x.bin"), [1, 0, 2]);
        session.CreateBase("base");

        File.WriteAllBytes(Path.Combine(Work, "x.bin"), [1, 0, 2, 3]);

        Assert.Contains("Binary files a/x.bin and b/x.bin differ (3 -> 4 bytes)", session.Diff());
    }
}
