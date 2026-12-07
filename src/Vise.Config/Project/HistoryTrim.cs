using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vise.Config.Project;

/// <summary>When old tool results become stubs.</summary>
[JsonConverter(typeof(HistoryTrimConverter))]
public enum HistoryTrim
{
    /// <summary>Only to keep the prompt within the model's window: the provider's cache breaks only when it has to.</summary>
    Window,

    /// <summary>Also to save money: once the cache has carried the results for more than resending the rest costs, or at the trigger.</summary>
    Price,

    /// <summary>Never by choice; a prompt the provider refuses as over its window is still shrunk.</summary>
    Off,
}

/// <summary>
/// <c>"window"</c>, <c>"price"</c> or <c>"off"</c>; <c>true</c> and <c>false</c>, as earlier files say it, are
/// <c>"window"</c> and <c>"off"</c>.
/// </summary>
public sealed class HistoryTrimConverter : JsonConverter<HistoryTrim>
{
    public static readonly IReadOnlyList<string> Names = ["window", "price", "off"];

    public override HistoryTrim Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.True => HistoryTrim.Window,
        JsonTokenType.False => HistoryTrim.Off,
        JsonTokenType.String => reader.GetString()?.ToLowerInvariant() switch
        {
            "window" => HistoryTrim.Window,
            "price" => HistoryTrim.Price,
            "off" => HistoryTrim.Off,
            var other => throw new JsonException($"history.trim is '{other}'; it is one of {string.Join(", ", Names)}"),
        },
        _ => throw new JsonException($"history.trim is one of {string.Join(", ", Names)}"),
    };

    public override void Write(Utf8JsonWriter writer, HistoryTrim value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Names[(int)value]);
}
