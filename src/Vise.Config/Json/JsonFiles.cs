using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vise.Config.Json;

/// <summary>Relaxed JSON reading, key-by-key merging, and atomic LF-formatted writing.</summary>
internal static class JsonFiles
{
    public static readonly JsonDocumentOptions Relaxed = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static JsonObject ParseObject(string json, string source)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: Relaxed) as JsonObject
                ?? throw new ConfigException($"{source}: the configuration must be a JSON object");
        }
        catch (JsonException e)
        {
            throw new ConfigException($"{source}: {e.Message}");
        }
    }

    public static JsonObject? ReadObject(string path) =>
        File.Exists(path) ? ParseObject(File.ReadAllText(path, Utf8NoBom), path) : null;

    // Keys match without case, as the configuration reads them.
    public static void Merge(JsonObject target, JsonObject over)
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

    public static string Format(JsonNode node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            node.WriteTo(writer);
        }

        return Utf8NoBom.GetString(buffer.GetBuffer(), 0, (int)buffer.Length) + "\n";
    }

    public static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is { Length: > 0 })
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, content, Utf8NoBom);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }

            throw;
        }
    }
}
