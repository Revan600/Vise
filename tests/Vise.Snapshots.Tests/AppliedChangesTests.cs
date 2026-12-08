using Vise.Workspace;

namespace Vise.Snapshots.Tests;

public sealed class AppliedChangesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-applied-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task Concurrent_reads_writes_and_clears_do_not_fail_on_journal_contention()
    {
        var objects = new ObjectStore(Path.Combine(root, "objects"));
        var hash = objects.Put("hello"u8.ToArray());
        var journalPath = Path.Combine(root, "journal.json");
        var changes = new[] { new AppliedChange("src/a.txt", hash, true) };
        var ct = TestContext.Current.CancellationToken;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));
        var writer = Task.Run(() =>
        {
            var store = new AppliedChanges(journalPath, objects);
            while (!cts.IsCancellationRequested)
            {
                store.Write(changes);
                store.Clear();
            }
        }, ct);

        var readers = Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
        {
            var store = new AppliedChanges(journalPath, objects);
            while (!cts.IsCancellationRequested)
            {
                var read = store.Read();
                Assert.True(read.Count is 0 or 1);
            }
        }, ct));

        await Task.WhenAll([writer, .. readers]);
    }
}
