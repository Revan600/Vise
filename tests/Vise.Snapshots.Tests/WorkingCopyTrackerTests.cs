using Vise.Workspace;

namespace Vise.Snapshots.Tests;

public sealed class WorkingCopyTrackerTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-tracker-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private WorkingCopyTracker Tracker() => new(Path.Combine(root, "work"), [], Path.Combine(root, "tracker.json"));

    private string File(string name, string content)
    {
        var path = Path.Combine(root, "work", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    private static List<string> Reads(WorkingCopyTracker tracker, DateTime? changedSince = null)
    {
        var reads = new List<string>();
        tracker.Scan(changedSince, onRead: (path, _) => reads.Add(path));
        return reads;
    }

    [Fact]
    public void Only_files_whose_size_or_time_moved_are_read_again()
    {
        File("a.txt", "a");
        var b = File("b.txt", "b");
        var tracker = Tracker();
        Assert.Equal(2, Reads(tracker).Count);

        System.IO.File.WriteAllText(b, "bb");

        Assert.Equal(["b.txt"], Reads(tracker));
    }

    [Fact]
    public void The_state_survives_a_new_tracker()
    {
        File("a.txt", "a");
        Reads(Tracker());

        Assert.Empty(Reads(Tracker()));
    }

    [Fact]
    public void Files_modified_since_an_action_started_are_read_even_when_they_look_unchanged()
    {
        var a = File("a.txt", "a");
        var tracker = Tracker();
        Reads(tracker);
        var started = System.IO.File.GetLastWriteTimeUtc(a);

        Assert.Equal(["a.txt"], Reads(tracker, changedSince: started));
    }
}
