using System.Text.Json.Nodes;
using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Wire;

/// <summary>One provider protocol: the request body, the authentication headers and the reply.</summary>
internal interface IWireFormat
{
    JsonObject BuildRequest(ModelRequest request, ProviderSettings settings);

    void Authenticate(HttpRequestMessage message, string apiKey, ProviderSettings settings);

    ModelResponse ParseResponse(JsonObject body);
}
