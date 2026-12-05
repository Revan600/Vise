using System.Text.Json.Serialization;

namespace Vise.Workspace;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OverlayState))]
internal sealed partial class OverlayJsonContext : JsonSerializerContext;
