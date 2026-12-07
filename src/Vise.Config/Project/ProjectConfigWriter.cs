using System.Text.Json.Nodes;
using Vise.Config.Json;

namespace Vise.Config.Project;

/// <summary>Validates and atomically writes <c>.vise/vise.json</c> or <c>.vise/local.json</c>.</summary>
public static class ProjectConfigWriter
{
    /// <summary>
    /// Merges <paramref name="patch"/> into the target file (or replaces it when <paramref name="replace"/> is true),
    /// refusing unknown keys or invalid shapes before touching disk.
    /// </summary>
    public static ProjectConfig Apply(string viseDirectory, JsonObject patch, bool local = false, bool replace = false)
    {
        var fileName = local ? ProjectConfigLoader.LocalFileName : ProjectConfigLoader.FileName;
        var targetPath = Path.Combine(viseDirectory, fileName);
        var updated = replace ? (JsonObject)patch.DeepClone() : JsonFiles.ReadObject(targetPath) ?? [];
        if (!replace)
        {
            JsonFiles.Merge(updated, patch);
        }

        // Validate the effective project configuration (shared + local) strictly before writing.
        JsonObject effective;
        if (local)
        {
            effective = JsonFiles.ReadObject(Path.Combine(viseDirectory, ProjectConfigLoader.FileName)) ?? [];
            JsonFiles.Merge(effective, updated);
        }
        else
        {
            effective = (JsonObject)updated.DeepClone();
            if (JsonFiles.ReadObject(Path.Combine(viseDirectory, ProjectConfigLoader.LocalFileName)) is { } existingLocal)
            {
                JsonFiles.Merge(effective, existingLocal);
            }
        }

        var config = ProjectConfigLoader.ParseStrict(effective, targetPath);
        JsonFiles.WriteAtomic(targetPath, JsonFiles.Format(updated));
        return config;
    }

    public static ProjectConfig ApplyJson(string viseDirectory, string json, string source, bool local = false, bool replace = false) =>
        Apply(viseDirectory, JsonFiles.ParseObject(json, source), local, replace);
}
