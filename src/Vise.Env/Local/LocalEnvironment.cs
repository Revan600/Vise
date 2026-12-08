using Vise.Abstractions.Env;
using Vise.Abstractions.IO;
using Vise.Abstractions.Vcs;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Workspace;

namespace Vise.Env.Local;

/// <summary>
/// How a local build area is watched for source files its commands write (code generators): the tracker, the files the
/// version control ignores, and the project's own exclusions; build output and caches are never taken into the work.
/// </summary>
public sealed record SourceWatch(
    WorkingCopyTracker Tracker,
    Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlySet<string>>>? Ignored = null,
    Func<string, bool>? Excluded = null);

/// <summary>
/// A build area on this machine, how it is watched for source files its commands write, and how it is brought to the
/// project's base before each build (none: the area is the project folder itself, or is kept at the base by other means).
/// </summary>
public sealed record LocalArea(BuildArea Area, SourceWatch? Sources = null, AreaBaseSync? Base = null);

/// <summary>
/// Build areas on this machine; result files are written straight into the local results folder. Each run takes a free
/// area, the one the session took last when that one is free (its build output is closest to the work; with
/// <paramref name="lastAreaFile"/> the session's later runs remember it too), and waits in line only when every area is busy. With an area's source watch, source files the commands write are found by comparing the area
/// before and after, handed back, and the new ones removed from the area, also when the commands fail or are stopped.
/// </summary>
public sealed class LocalEnvironment(
    string name, IReadOnlyList<LocalArea> areas, CommandRunner runner, string logDirectory, Action<string> notify, string? lastAreaFile = null)
    : IEnvironment
{
    private const int NamedInNote = 5;

    // The area the session's last build took; -1 before the first, read from lastAreaFile then.
    private int last = -1;
    private bool lastRead;

    public LocalEnvironment(string name, BuildArea area, CommandRunner runner, string logDirectory, Action<string> notify, SourceWatch? sources = null)
        : this(name, [new LocalArea(area, sources)], runner, logDirectory, notify)
    {
    }

    public string Name => name;

    public async Task<EnvironmentRun> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
    {
        var (slot, held) = await AcquireAsync(cancellationToken);
        using (held)
        {
            var area = slot.Area;
            if (slot.Base is { } sync)
            {
                try
                {
                    if (await sync.SyncAsync(cancellationToken) is { } note)
                    {
                        notify(note);
                    }
                }
                catch (Exception e) when (e is VcsException or IOException or UnauthorizedAccessException)
                {
                    // A build of an area off the base would test something else than the agent reads.
                    return EnvironmentRun.Of(CommandSequence.Failed("bring the build area to the base", $"could not bring build area {area.Root} to the base: {e.Message}",
                        Path.Combine(logDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-base.log"), TimeSpan.Zero));
                }
            }

            var before = slot.Sources?.Tracker.Scan();
            var started = DateTime.UtcNow;
            Written? written = null;
            try
            {
                area.Apply(changes);
                var results = await CommandSequence.RunAsync(runner, new LocalShell(area.Root), commands, resultsDirectory, logDirectory, cancellationToken);
                written = before is null ? null : await WrittenAsync(slot, before, changes, started, report: true, cancellationToken);
                return new EnvironmentRun(results, written?.Files ?? new Dictionary<string, byte[]?>());
            }
            finally
            {
                if (before is not null)
                {
                    written = await RemoveCreatedAsync(slot, written, before, changes, started);
                }

                area.Revert();
                if (before is not null && slot.Base is { } baseSync)
                {
                    // A file the build changed stays so in the area: the next sync puts it back for whoever builds there.
                    try
                    {
                        baseSync.Touched(written?.Kept);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        notify($"could not update build area base record for {area.Root}: {e.Message}");
                    }
                }
            }
        }
    }

    private async Task<(LocalArea Slot, IDisposable Held)> AcquireAsync(CancellationToken cancellationToken)
    {
        if (areas.Count <= 1)
        {
            var only = areas.Count == 1 ? areas[0] : throw new InvalidOperationException($"environment '{name}' has no build area");
            var held = await only.Area.AcquireAsync(notify, cancellationToken);
            // Noted even alone: the session's later runs may build in a pool that holds this area too.
            Remember(0);
            return (only, held);
        }

        var announced = false;
        while (true)
        {
            foreach (var i in Order())
            {
                if (areas[i].Area.TryAcquire() is { } held)
                {
                    Remember(i);
                    return (areas[i], held);
                }
            }

            if (!announced)
            {
                notify($"all {areas.Count} build areas are busy; waiting in line");
                announced = true;
            }

            await Task.Delay(BuildArea.LockRetry, cancellationToken);
        }
    }

    private int IndexOf(string root)
    {
        for (var i = 0; i < areas.Count; i++)
        {
            if (string.Equals(areas[i].Area.Root, root, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    // A lost note only costs the next run a build in another area.
    private void Remember(int index)
    {
        last = index;
        if (lastAreaFile is null)
        {
            return;
        }

        try
        {
            AtomicFile.WriteText(lastAreaFile, areas[index].Area.Root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            notify($"could not note the build area {areas[index].Area.Root} for the session's next run: {e.Message}");
        }
    }

    // A note that cannot be read is no note: the build takes any free area.
    private string LastArea()
    {
        try
        {
            return lastAreaFile is not null && File.Exists(lastAreaFile) ? AtomicFile.ReadText(lastAreaFile).Trim() : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // The area taken last first, then the rest in the configured order.
    private IEnumerable<int> Order()
    {
        if (!lastRead)
        {
            lastRead = true;
            var root = LastArea();
            last = root.Length == 0 ? -1 : IndexOf(root);
        }

        if (last >= 0)
        {
            yield return last;
        }

        for (var i = 0; i < areas.Count; i++)
        {
            if (i != last)
            {
                yield return i;
            }
        }
    }

    // Kept: what the build changed that stays changed in the area (null: unknown, the ignore rules failed).
    private sealed record Written(Dictionary<string, byte[]?> Files, List<string> Created, List<string>? Kept);

    // The folders the run made for the files it made, from the deepest up, while they are empty.
    private static void RemoveEmptyFolders(string root, string? folder, DateTime started)
    {
        for (; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var full = Path.Combine(root, folder);
            if (!Directory.Exists(full) || Directory.GetCreationTimeUtc(full) < started || Directory.EnumerateFileSystemEntries(full).Any())
            {
                return;
            }

            Directory.Delete(full);
        }
    }

    private async Task<Written> WrittenAsync(
        LocalArea slot, IReadOnlyDictionary<string, TrackedFile> before, IReadOnlyDictionary<string, byte[]?> changes, DateTime started, bool report,
        CancellationToken cancellationToken)
    {
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var after = slot.Sources!.Tracker.Scan(changedSince: started, onRead: (path, content) => contents[path] = content);
        byte[] Content(string path) => contents.TryGetValue(path, out var content) ? content : File.ReadAllBytes(Path.Combine(slot.Area.Root, path));

        var candidates = new List<string>();
        foreach (var (path, file) in after)
        {
            if (!changes.ContainsKey(path) && (!before.TryGetValue(path, out var old) || old.Hash != file.Hash))
            {
                candidates.Add(path);
            }
        }

        candidates.AddRange(before.Keys.Where(p => !after.ContainsKey(p) && !changes.ContainsKey(p)));
        IReadOnlySet<string> ignored = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            ignored = slot.Sources.Ignored is { } rules ? await rules(candidates, cancellationToken) : ignored;
        }
        catch (Exception e) when (e is VcsException or IOException)
        {
            // Without the ignore rules a cache would pass for a source and a kept cache for litter: take and remove nothing.
            notify($"the build wrote {candidates.Count} file(s), and the version control could not say which it ignores ({e.Message}); "
                + "none is taken into the work or removed from the build area");
            return new Written([], [], null);
        }

        var left = candidates.Where(p => ignored.Contains(p) || slot.Sources.Excluded?.Invoke(p) == true).ToHashSet(StringComparer.Ordinal);
        // A source a build generates is text; a binary file it writes, new or again (a cache from an earlier run), is its output.
        left.UnionWith(candidates.Where(p => !left.Contains(p) && after.ContainsKey(p) && BinaryContent.Is(Content(p))));
        if (report && left.Count > 0)
        {
            notify($"the build wrote {left.Count} file(s) the work leaves out (ignored, excluded or binary output), such as "
                + string.Join(", ", left.Order(StringComparer.Ordinal).Take(NamedInNote)));
        }

        var files = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var path in candidates.Where(p => !left.Contains(p)))
        {
            files[path] = after.ContainsKey(path) ? Content(path) : null;
        }

        // What the build made leaves the folder, taken or not, unless the version control ignores it (caches it keeps on purpose).
        var created = candidates.Where(p => after.ContainsKey(p) && !before.ContainsKey(p) && !ignored.Contains(p)).ToList();
        var rewritten = files.Keys.Where(p => !created.Contains(p)).ToList();
        if (report && rewritten.Count > 0)
        {
            notify($"the build changed {string.Join(", ", rewritten)} in {slot.Area.Root}; the work takes them when the run builds, "
                + "the folder keeps the build's version");
        }

        return new Written(files, created, [.. candidates.Where(p => !ignored.Contains(p) && !created.Contains(p))]);
    }

    // After a failed or stopped run nothing was taken: the files it made are found now, so the area is left as it was.
    private async Task<Written?> RemoveCreatedAsync(
        LocalArea slot, Written? written, IReadOnlyDictionary<string, TrackedFile> before, IReadOnlyDictionary<string, byte[]?> changes, DateTime started)
    {
        try
        {
            written ??= await WrittenAsync(slot, before, changes, started, report: false, CancellationToken.None);
            foreach (var path in written.Created)
            {
                var full = Path.Combine(slot.Area.Root, path);
                if (File.Exists(full) && File.GetAttributes(full).HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(full, File.GetAttributes(full) & ~FileAttributes.ReadOnly);
                }

                File.Delete(full);
                RemoveEmptyFolders(slot.Area.Root, Path.GetDirectoryName(path), started);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            notify($"files the build made in {slot.Area.Root} could not all be removed: {e.Message}");
        }

        return written;
    }
}
