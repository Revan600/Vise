using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vise.Bench.Review;

/// <summary>A defect a review must find: <see cref="Pattern"/> is a case-blind regular expression over a finding's line.</summary>
public sealed record MustFind(string Class, string What, string Pattern);

/// <summary>
/// One work of the reviewer bench: the base it starts from, the revision that holds the work, and what a review of it
/// must find; a clean entry is right work, flagged when a finding matches <see cref="FalseAlarm"/>.
/// </summary>
public sealed record BenchEntry(string Name, string? Base, string? Work, IReadOnlyList<MustFind> Must, bool Clean, string? FalseAlarm);

/// <summary>The project's reviewer bench, <c>.vise/bench/entries.json</c>: <c>{"entries": [...]}</c>.</summary>
public static class BenchEntries
{
    public static IReadOnlyList<BenchEntry> Load(string path)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path));
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}");
        }

        var entries = root?["entries"] as JsonArray ?? throw new InvalidDataException($"{path}: no \"entries\" array");
        return [.. entries.OfType<JsonObject>().Select(e => new BenchEntry(
            e["name"]?.ToString() ?? throw new InvalidDataException($"{path}: an entry without a name"),
            e["base"]?.ToString(),
            (e["work"] ?? e["commit"])?.ToString(),
            [.. (e["must"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new MustFind(
                m["class"]?.ToString() ?? "?", m["what"]?.ToString() ?? "", m["pattern"]?.ToString() ?? throw new InvalidDataException($"{path}: a must without a pattern")))],
            e["clean"]?.GetValue<bool>() ?? false,
            e["falseAlarm"]?.ToString()))];
    }
}
