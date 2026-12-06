using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vise.Bench.Ab;

/// <param name="Brief">The brief's full path.</param>
public sealed record AbTask(string Name, string Base, string Brief);

/// <summary>A variant of the implementer: its provider, and what it changes in the project's <c>.vise</c>.</summary>
/// <param name="Config">Merged into <c>.vise/vise.json</c> (objects merge, anything else replaces).</param>
/// <param name="Files"><c>.vise</c> file name to the full path of its variant (<c>rules.md</c>, <c>review.md</c>).</param>
public sealed record AbArm(string Name, string Provider, string? ReviewProvider, JsonObject? Config, IReadOnlyDictionary<string, string> Files);

/// <summary>One run of an A/B: a task on an arm, the n-th time.</summary>
public sealed record AbCell(AbTask Task, AbArm Arm, int Repeat)
{
    public string Zone => $"{Task.Name}-{Arm.Name}-{Repeat}";
}

/// <summary>
/// An A/B of implementers (<c>vise bench ab --plan</c>): tasks, arms and repeats, every task on every arm that many times,
/// each run in a workspace of its own. Paths in the plan are relative to the plan file.
/// </summary>
public sealed record AbPlan(IReadOnlyList<AbTask> Tasks, IReadOnlyList<AbArm> Arms, int Repeats)
{
    public IEnumerable<AbCell> Cells => Tasks.SelectMany(t => Arms.SelectMany(a => Enumerable.Range(1, Repeats).Select(n => new AbCell(t, a, n))));

    public static AbPlan Load(string path)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException($"{path}: not a JSON object");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}");
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string Required(JsonNode? node, string what) => node?.ToString() is { Length: > 0 } text ? text : throw new InvalidDataException($"{path}: {what} is missing");
        string Full(string relative) => Path.GetFullPath(Path.Combine(folder, relative));

        var tasks = (root["tasks"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(t => new AbTask(Required(t["name"], "a task's name"), Required(t["base"], "a task's base"), Full(Required(t["brief"], "a task's brief"))))
            .ToList();
        var arms = (root["arms"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(a => new AbArm(
                Required(a["name"], "an arm's name"),
                Required(a["provider"], "an arm's provider"),
                a["reviewProvider"]?.ToString(),
                a["config"]?.DeepClone() as JsonObject,
                (a["files"] as JsonObject ?? []).ToDictionary(f => f.Key, f => Full(Required(f.Value, $"the file {f.Key}")))))
            .ToList();
        var repeats = root["repeats"]?.GetValue<int>() ?? 1;
        if (tasks.Count == 0 || arms.Count == 0 || repeats < 1)
        {
            throw new InvalidDataException($"{path}: needs tasks, arms and repeats of at least 1");
        }

        if (tasks.Concat<object>(arms).Select(x => x is AbTask t ? "task " + t.Name : "arm " + ((AbArm)x).Name).GroupBy(n => n).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new InvalidDataException($"{path}: {twice.Key} is named twice");
        }

        return new AbPlan(tasks, arms, repeats);
    }

    /// <summary>The project's configuration with an arm's changes: objects merge key by key, anything else replaces.</summary>
    public static JsonObject Merge(JsonObject project, JsonObject? arm)
    {
        var merged = project.DeepClone().AsObject();
        foreach (var (key, value) in arm ?? [])
        {
            merged[key] = merged[key] is JsonObject inner && value is JsonObject change ? Merge(inner, change) : value?.DeepClone();
        }

        return merged;
    }
}
