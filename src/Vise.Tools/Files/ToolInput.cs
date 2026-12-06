using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;

namespace Vise.Tools.Files;

internal static class ToolInput
{
    public static string? String(JsonObject input, string name) => input[name]?.ToString();

    public static string RequiredString(JsonObject input, string name) =>
        String(input, name) is { Length: > 0 } value ? value : throw new ToolInputException($"{name} is required");

    public static bool Bool(JsonObject input, string name) => input[name]?.ToString() is "true" or "True";

    public static int? Int(JsonObject input, string name) =>
        input[name] is JsonValue value && (value.TryGetValue<int>(out var n) || int.TryParse(value.ToString(), out n)) ? n : null;
}
