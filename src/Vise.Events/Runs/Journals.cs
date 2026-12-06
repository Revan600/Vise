using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Contracts.Events;

namespace Vise.Events.Runs;

/// <summary>Reading journals from outside the run that writes them.</summary>
public static class Journals
{
    private const int TailBytes = 64 * 1024;

    /// <summary>
    /// Ends a journal whose run ended without saying so (stopped, stalled, killed) with a <c>runner_end</c> of that status,
    /// so readers see it ended instead of waiting for silence. A journal that already ends is left alone.
    /// </summary>
    public static bool MarkEnded(string path, string status, DateTimeOffset now)
    {
        if (!File.Exists(path) || LastType(path) == "runner_end")
        {
            return false;
        }

        var line = JsonSerializer.Serialize<RunEvent>(new RunnerEnd(now, status, 0, 0), RunEventJsonContext.Default.RunEvent);
        try
        {
            // The run's own writer may still hold the journal open: share it for writing, as the writer does.
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            stream.Write(System.Text.Encoding.UTF8.GetBytes(line + "\n"));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The events at the end of a journal, oldest first; lines that are not events are skipped.</summary>
    public static IReadOnlyList<JsonObject> Tail(string path, int count)
    {
        var events = new List<JsonObject>();
        foreach (var line in TailLines(path).TakeLast(count))
        {
            try
            {
                if (JsonNode.Parse(line) is JsonObject e)
                {
                    events.Add(e);
                }
            }
            catch (JsonException)
            {
                // A line being written.
            }
        }

        return events;
    }

    /// <summary>Every event of a journal.</summary>
    public static IEnumerable<JsonObject> All(string path)
    {
        if (!File.Exists(path))
        {
            yield break;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            JsonObject? e = null;
            try
            {
                e = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                // A line being written.
            }

            if (e is not null)
            {
                yield return e;
            }
        }
    }

    private static string? LastType(string path) => Tail(path, 1) is [var last] ? last["type"]?.ToString() : null;

    private static List<string> TailLines(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var start = Math.Max(0, stream.Length - TailBytes);
        stream.Position = start;
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (start > 0 && lines.Count > 0)
        {
            lines.RemoveAt(0);
        }

        return lines;
    }
}
