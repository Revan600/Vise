using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vise.Config.Providers;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(ProvidersFile))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext;
