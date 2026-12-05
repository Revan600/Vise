using System.Text.Json.Serialization;

namespace Vise.Workspace;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, TrackedFile>))]
internal sealed partial class TrackerJsonContext : JsonSerializerContext;
