using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Vise.Config.Json;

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

    /// <summary>The project's configuration, or the defaults when the project has none.</summary>
    public static ProjectConfig Load(string viseDirectory)
    {
        var (merged, source) = ReadMerged(viseDirectory);
        if (merged is null)
        {
            return new ProjectConfig();
        }

        try
        {
            return merged.Deserialize(ProjectJsonContext.Default.ProjectConfig) ?? new ProjectConfig();
        }
        catch (JsonException e)
        {
            throw new ConfigException($"{Path.Combine(viseDirectory, source)}: {e.Message}");
        }
    }

    internal static (JsonObject? Merged, string Source) ReadMerged(string viseDirectory)
    {
        var shared = JsonFiles.ReadObject(Path.Combine(viseDirectory, FileName));
        var local = JsonFiles.ReadObject(Path.Combine(viseDirectory, LocalFileName));
        if (shared is null && local is null)
        {
            return (null, FileName);
        }

        var merged = shared ?? [];
        if (local is not null)
        {
            JsonFiles.Merge(merged, local);
        }

        return (merged, local is null ? FileName : $"{FileName} with {LocalFileName}");
    }

    /// <summary>Deserializes a merged project configuration, refusing unknown property names.</summary>
    internal static ProjectConfig ParseStrict(JsonObject node, string source)
    {
        try
        {
            return node.Deserialize(StrictProjectJsonContext.Default.ProjectConfig) ?? new ProjectConfig();
        }
        catch (JsonException e)
        {
            throw new ConfigException($"{source}: {e.Message}");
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

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ProjectConfig))]
internal sealed partial class StrictProjectJsonContext : JsonSerializerContext;
