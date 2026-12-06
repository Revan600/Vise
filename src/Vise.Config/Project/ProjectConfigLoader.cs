using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Vise.Config.Project;

/// <summary>
/// Reads <c>.vise/vise.json</c>, the project's configuration under version control, and over it <c>.vise/local.json</c>,
/// this machine's own settings kept out of version control: an object in local.json goes into the same object of
/// vise.json key by key, anything else (a value, a list) replaces it.
/// </summary>
public static class ProjectConfigLoader
{
    public const string FileName = "vise.json";
    public const string LocalFileName = "local.json";

    private static readonly JsonDocumentOptions Relaxed = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The project's configuration, or the defaults when the project has none.</summary>
    public static ProjectConfig Load(string viseDirectory)
    {
        var shared = Read(Path.Combine(viseDirectory, FileName));
        var local = Read(Path.Combine(viseDirectory, LocalFileName));
        if (shared is null && local is null)
        {
            return new ProjectConfig();
        }

        var merged = shared ?? [];
        if (local is not null)
        {
            Merge(merged, local);
        }

        try
        {
            return merged.Deserialize(ProjectJsonContext.Default.ProjectConfig) ?? new ProjectConfig();
        }
        catch (JsonException e)
        {
            var source = local is null ? FileName : $"{FileName} with {LocalFileName}";
            throw new ConfigException($"{Path.Combine(viseDirectory, source)}: {e.Message}");
        }
    }

    private static JsonObject? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(File.ReadAllText(path), documentOptions: Relaxed) as JsonObject
                ?? throw new ConfigException($"{path}: the configuration is a JSON object");
        }
        catch (JsonException e)
        {
            throw new ConfigException($"{path}: {e.Message}");
        }
    }

    // Keys match without case, as the configuration reads them.
    private static void Merge(JsonObject target, JsonObject over)
    {
        foreach (var (key, value) in over.ToList())
        {
            var existing = target.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (existing.Key is not null && existing.Value is JsonObject inner && value is JsonObject innerOver)
            {
                Merge(inner, innerOver);
                continue;
            }

            if (existing.Key is not null)
            {
                target.Remove(existing.Key);
            }

            target[key] = value?.DeepClone();
        }
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(ProjectConfig))]
internal sealed partial class ProjectJsonContext : JsonSerializerContext;
