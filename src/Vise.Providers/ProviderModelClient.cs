using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pricing;
using Vise.Providers.Wire;

namespace Vise.Providers;

internal sealed class ProviderModelClient(
    ProviderSettings settings, string apiKey, IWireFormat wire, ProviderHttp http, ICostCalculator cost, string? session = null)
    : IModelClient
{
    public string Provider => settings.Name;

    public string Model => settings.Model;

    public long WindowTokens => settings.WindowTokens;

    public long MaxOutputTokens => settings.MaxTokens;

    public async Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var body = wire.BuildRequest(request, settings);
        var reply = await http.PostAsync(settings.Name, () =>
        {
            var message = new HttpRequestMessage(HttpMethod.Post, settings.Url) { Content = ProviderHttp.JsonContent(body) };
            wire.Authenticate(message, apiKey, settings);
            foreach (var (name, value) in settings.Headers ?? [])
            {
                // The key's headers are Vise's own: the file cannot replace them or send a second value.
                if (!ProviderHeaders.IsKey(name))
                {
                    message.Headers.TryAddWithoutValidation(name, ProviderHeaders.Expand(value, session));
                }
            }

            return message;
        }, cancellationToken, wire.Fault);
        var response = wire.ParseResponse(reply);
        return response with { CostUsd = cost.Cost(response) };
    }
}
