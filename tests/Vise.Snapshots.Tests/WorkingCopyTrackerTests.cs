using Vise.Workspace;

namespace Vise.Snapshots.Tests;

public sealed class WorkingCopyTrackerTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-tracker-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private WorkingCopyTracker Tracker() => new(Path.Combine(root, "work"), [], Path.Combine(root, "tracker.bin"));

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

    [Fact]
    public async Task Parallel_scans_sharing_one_cache_file_succeed_even_when_locked()
    {
        for (var i = 0; i < 20; i++)
        {
            File($"src/f{i}.cs", $"class C{i} {{ }}");
        }

        // Many concurrent runs starting at once must never fail on tracker.bin contention.
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Tracker().Scan())));
        Assert.All(results, r => Assert.Equal(20, r.Count));

        // Even if another process holds tracker.bin without sharing, Scan still succeeds by falling back.
        using (new FileStream(Path.Combine(root, "tracker.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(20, Tracker().Scan().Count);
        }
    }

    [Fact]
    public void Skipped_folders_excluded_extensions_and_locked_files_do_not_break_scan()
    {
        File("src/app.cpp", "int main() { return 0; }");
        var lockedSource = File("src/busy.cpp", "int busy() { return 1; }");
        var lockedBinary = File("src/app.pdb", "pdb-data");
        var ignoredDirFile = File("Build/gen.cpp", "int gen() { return 2; }");
        var ignoredDirPdb = File("Build/app.pdb", "build-pdb");

        var tracker = new WorkingCopyTracker(
            Path.Combine(root, "work"), [], Path.Combine(root, "tracker.bin"),
            skipPath: p => string.Equals(p, "Build/", StringComparison.OrdinalIgnoreCase));

        using var lock1 = new FileStream(lockedSource, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var lock2 = new FileStream(lockedBinary, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var lock3 = new FileStream(ignoredDirFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var lock4 = new FileStream(ignoredDirPdb, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var scanned = tracker.Scan(include: p => p.EndsWith(".cpp", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(["src/app.cpp"], scanned.Keys.Order().ToArray());
    }
}
