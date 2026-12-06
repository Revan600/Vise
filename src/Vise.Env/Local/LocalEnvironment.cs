using Vise.Abstractions.Env;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Workspace;

namespace Vise.Env.Local;

/// <summary>
/// A build area on this machine; result files are written straight into the local results folder. With
/// <paramref name="sources"/>, source files the commands write (code generators) are found by comparing the area before
/// and after, handed back, and the new ones removed from the area.
/// </summary>
public sealed class LocalEnvironment(
    string name, BuildArea area, CommandRunner runner, string logDirectory, Action<string> notify, WorkingCopyTracker? sources = null) : IEnvironment
{
    public string Name => name;

    public async Task<EnvironmentRun> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
    {
        using var held = await area.AcquireAsync(notify, cancellationToken);
        try
        {
            var before = sources?.Scan();
            var started = DateTime.UtcNow;
            area.Apply(changes);
            var results = await CommandSequence.RunAsync(runner, new LocalShell(area.Root), commands, resultsDirectory, logDirectory, cancellationToken);
            return new EnvironmentRun(results, before is null ? new Dictionary<string, byte[]?>() : Written(before, changes, started));
        }
        finally
        {
            area.Revert();
        }
    }

    private Dictionary<string, byte[]?> Written(IReadOnlyDictionary<string, TrackedFile> before, IReadOnlyDictionary<string, byte[]?> changes, DateTime started)
    {
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var after = sources!.Scan(changedSince: started, onRead: (path, content) => contents[path] = content);
        var written = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var (path, file) in after)
        {
            if (!changes.ContainsKey(path) && (!before.TryGetValue(path, out var old) || old.Hash != file.Hash))
            {
                written[path] = contents.TryGetValue(path, out var content) ? content : File.ReadAllBytes(Path.Combine(area.Root, path));
            }
        }

        foreach (var path in before.Keys.Where(p => !after.ContainsKey(p) && !changes.ContainsKey(p)))
        {
            written[path] = null;
        }

        var created = written.Where(w => w.Value is not null && !before.ContainsKey(w.Key)).Select(w => w.Key).ToList();
        foreach (var path in created)
        {
            File.Delete(Path.Combine(area.Root, path));
        }

        var rewritten = written.Keys.Except(created).ToList();
        if (rewritten.Count > 0)
        {
            notify($"the build changed {string.Join(", ", rewritten)} in {area.Root}; the work takes them, the folder keeps the build's version");
        }

        return written;
    }
}
