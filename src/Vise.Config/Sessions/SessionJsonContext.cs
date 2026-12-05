using System.Text.Json.Serialization;

namespace Vise.Config.Sessions;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(SessionInfo))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;
