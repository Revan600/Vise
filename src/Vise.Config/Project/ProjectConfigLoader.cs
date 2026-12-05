using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vise.Config.Project;

public static class ProjectConfigLoader
{
    public const string FileName = "vise.json";

    /// <summary>The project's configuration, or the defaults when the project has none.</summary>
    public static ProjectConfig Load(string viseDirectory)
    {
        var path = Path.Combine(viseDirectory, FileName);
        if (!File.Exists(path))
        {
            return new ProjectConfig();
        }

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), ProjectJsonContext.Default.ProjectConfig) ?? new ProjectConfig();
        }
        catch (JsonException e)
        {
            throw new ConfigException($"{path}: {e.Message}");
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
