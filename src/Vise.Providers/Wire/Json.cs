using System.Text.Json.Nodes;

namespace Vise.Providers.Wire;

internal static class Json
{
    public static long Long(JsonNode? node, string name) =>
        node?[name] is JsonValue value && value.TryGetValue<long>(out var n) ? n : 0;

    public static double? Double(JsonNode? node, string name) =>
        node?[name] is JsonValue value && value.TryGetValue<double>(out var n) ? n : null;
}
