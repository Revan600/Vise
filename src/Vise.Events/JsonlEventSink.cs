using System.Text.Json;
using Vise.Abstractions.Events;
using Vise.Contracts.Events;

namespace Vise.Events;

/// <summary>Appends one JSON line per event and flushes it, so readers see a run as it goes.</summary>
public sealed class JsonlEventSink : IEventSink, IDisposable
{
    private readonly StreamWriter writer;
    private readonly Lock gate = new();

    public JsonlEventSink(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // One line end on every system: a journal reads the same wherever it was written.
        writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { NewLine = "\n" };
    }

    public void Write(RunEvent runEvent)
    {
        var line = JsonSerializer.Serialize(runEvent, RunEventJsonContext.Default.RunEvent);
        lock (gate)
        {
            writer.WriteLine(line);
            writer.Flush();
        }
    }

    public void Dispose() => writer.Dispose();
}
