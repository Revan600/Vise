using Vise.Abstractions.IO;
using System.Globalization;
using Vise.Contracts.Host;

namespace Vise.Events.Runs;

/// <summary>A run of this machine as its registry entry tells it.</summary>
/// <param name="Journals">The event journals the run writes: its own and those of its reviewers.</param>
public sealed record RunRecord(string Id, int ProcessId, DateTimeOffset Started, string Zone, string Workspace, IReadOnlyList<string> Journals);

/// <summary>
/// The runs going on this machine (<c>~/.vise/runs</c>), for <c>vise stop</c> and <c>vise watch</c>. A run holds its lock
/// file open without sharing while it lives, so a run that died is told from a live one; next to it, a text file says
/// what the run is, and a stop file asks it to stop.
/// </summary>
public sealed class RunRegistry(string dir)
{
    public string Directory => dir;

    public RunEntry Register(string zone, string workspace, DateTimeOffset started)
    {
        System.IO.Directory.CreateDirectory(dir);
        var id = string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{Guid.NewGuid():N}")[..^24];
        var held = new FileStream(LockFile(id), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        var entry = new RunEntry(this, id, held, new RunRecord(id, Environment.ProcessId, started, zone, workspace, []));
        entry.Save();
        return entry;
    }

    /// <summary>The live runs; entries of runs that died are cleared.</summary>
    public IReadOnlyList<RunRecord> Live()
    {
        if (!System.IO.Directory.Exists(dir))
        {
            return [];
        }

        var live = new List<RunRecord>();
        foreach (var info in System.IO.Directory.EnumerateFiles(dir, "*.run"))
        {
            var id = Path.GetFileNameWithoutExtension(info);
            if (!Alive(id))
            {
                Clear(id);
                continue;
            }

            if (Read(info) is { } record)
            {
                live.Add(record);
            }
        }

        return [.. live.OrderBy(r => r.Started)];
    }

    /// <summary>Asks a run to stop; it checks every second.</summary>
    public void RequestStop(string id) => File.WriteAllText(StopFile(id), "stop\n");

    /// <summary>Whether the run's process still holds its lock.</summary>
    public bool Alive(string id)
    {
        try
        {
            using var probe = new FileStream(LockFile(id), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or UnauthorizedAccessException)
        {
            // DeleteOnClose lock in pending-delete state throws UnauthorizedAccessException on Windows while the process exits.
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    internal string LockFile(string id) => Path.Combine(dir, id + ".lock");

    internal string InfoFile(string id) => Path.Combine(dir, id + ".run");

    internal string StopFile(string id) => Path.Combine(dir, id + ".stop");

    internal void Clear(string id)
    {
        foreach (var file in new[] { InfoFile(id), StopFile(id), LockFile(id) })
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Held by its run again, pending delete, or gone already.
            }
        }
    }

    // The format is the contract of HostFiles.Runs.
    public static string Format(RunRecord record) => string.Join('\n',
        [HostFiles.RunHeader, record.Id, record.ProcessId.ToString(CultureInfo.InvariantCulture), record.Started.ToString("O", CultureInfo.InvariantCulture),
         record.Zone, record.Workspace, .. record.Journals]) + "\n";

    private static RunRecord? Read(string file)
    {
        string[] lines;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var list = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                list.Add(line);
            }

            lines = [.. list];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return lines.Length >= 6 && lines[0] == HostFiles.RunHeader && int.TryParse(lines[2], CultureInfo.InvariantCulture, out var pid)
            && DateTimeOffset.TryParse(lines[3], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started)
            ? new RunRecord(lines[1], pid, started, lines[4], lines[5], [.. lines.Skip(6).Where(l => l.Length > 0)])
            : null;
    }
}

/// <summary>A run's own entry in the registry, held while it lives.</summary>
public sealed class RunEntry : IDisposable
{
    private readonly RunRegistry registry;
    private readonly FileStream held;
    private readonly Lock gate = new();

    internal RunEntry(RunRegistry registry, string id, FileStream held, RunRecord record)
    {
        this.registry = registry;
        this.held = held;
        Id = id;
        Record = record;
    }

    public string Id { get; }

    public RunRecord Record { get; private set; }

    public bool StopRequested => File.Exists(registry.StopFile(Id));

    public void AddJournal(string path)
    {
        lock (gate)
        {
            Record = Record with { Journals = [.. Record.Journals, Path.GetFullPath(path)] };
            Save();
        }
    }

    internal void Save()
    {
        AtomicFile.WriteText(registry.InfoFile(Id), RunRegistry.Format(Record));
    }

    public void Dispose()
    {
        registry.Clear(Id);
        held.Dispose();
    }
}
