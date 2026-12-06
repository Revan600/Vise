using Vise.Abstractions.Env;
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
/// A build area on this machine; result files are written straight into the local results folder. With
/// <paramref name="sources"/>, source files the commands write are found by comparing the area before and after, handed
/// back, and the new ones removed from the area, also when the commands fail or are stopped.
/// </summary>
public sealed class LocalEnvironment(
    string name, BuildArea area, CommandRunner runner, string logDirectory, Action<string> notify, SourceWatch? sources = null) : IEnvironment
{
    private const int NamedInNote = 5;

    public string Name => name;

    public async Task<EnvironmentRun> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
    {
        using var held = await area.AcquireAsync(notify, cancellationToken);
        var before = sources?.Tracker.Scan();
        var started = DateTime.UtcNow;
        Written? written = null;
        try
        {
            area.Apply(changes);
            var results = await CommandSequence.RunAsync(runner, new LocalShell(area.Root), commands, resultsDirectory, logDirectory, cancellationToken);
            written = before is null ? null : await WrittenAsync(before, changes, started, report: true, cancellationToken);
            return new EnvironmentRun(results, written?.Files ?? new Dictionary<string, byte[]?>());
        }
        finally
        {
            if (before is not null)
            {
                await RemoveCreatedAsync(written, before, changes, started);
            }

            area.Revert();
        }
    }

    private sealed record Written(Dictionary<string, byte[]?> Files, List<string> Created);

    // The folders the run made for the files it made, from the deepest up, while they are empty.
    private void RemoveEmptyFolders(string? folder, DateTime started)
    {
        for (; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var full = Path.Combine(area.Root, folder);
            if (!Directory.Exists(full) || Directory.GetCreationTimeUtc(full) < started || Directory.EnumerateFileSystemEntries(full).Any())
            {
                return;
            }

            Directory.Delete(full);
        }
    }

    private async Task<Written> WrittenAsync(
        IReadOnlyDictionary<string, TrackedFile> before, IReadOnlyDictionary<string, byte[]?> changes, DateTime started, bool report,
        CancellationToken cancellationToken)
    {
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var after = sources!.Tracker.Scan(changedSince: started, onRead: (path, content) => contents[path] = content);
        byte[] Content(string path) => contents.TryGetValue(path, out var content) ? content : File.ReadAllBytes(Path.Combine(area.Root, path));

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
            ignored = sources.Ignored is { } rules ? await rules(candidates, cancellationToken) : ignored;
        }
        catch (Exception e) when (e is VcsException or IOException)
        {
            // Without the ignore rules a cache would pass for a source and a kept cache for litter: take and remove nothing.
            notify($"the build wrote {candidates.Count} file(s), and the version control could not say which it ignores ({e.Message}); "
                + "none is taken into the work or removed from the build area");
            return new Written([], []);
        }

        var left = candidates.Where(p => ignored.Contains(p) || sources.Excluded?.Invoke(p) == true).ToHashSet(StringComparer.Ordinal);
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
            notify($"the build changed {string.Join(", ", rewritten)} in {area.Root}; the work takes them when the run builds, "
                + "the folder keeps the build's version");
        }

        return new Written(files, created);
    }

    // After a failed or stopped run nothing was taken: the files it made are found now, so the area is left as it was.
    private async Task RemoveCreatedAsync(
        Written? written, IReadOnlyDictionary<string, TrackedFile> before, IReadOnlyDictionary<string, byte[]?> changes, DateTime started)
    {
        try
        {
            written ??= await WrittenAsync(before, changes, started, report: false, CancellationToken.None);
            foreach (var path in written.Created)
            {
                var full = Path.Combine(area.Root, path);
                if (File.Exists(full) && File.GetAttributes(full).HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(full, File.GetAttributes(full) & ~FileAttributes.ReadOnly);
                }

                File.Delete(full);
                RemoveEmptyFolders(Path.GetDirectoryName(path), started);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            notify($"files the build made in {area.Root} could not all be removed: {e.Message}");
        }
    }
}
