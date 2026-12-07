using System.Text.Json.Nodes;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pool;
using Vise.Providers.Pricing;
using Vise.Providers.Wire;

namespace Vise.Providers;

/// <param name="rateDir">Where the rate ledgers of providers with limits live; null leaves requests unpaced.</param>
/// <param name="pool">Its <c>switchAfter</c> is also how many failures in a row end a conversation's hold on one upstream.</param>
/// <param name="note">Where a conversation's moves between upstreams are told; null tells them as warnings.</param>
/// <param name="session">The session id its clients put in a provider's headers for <c>{session}</c>.</param>
public sealed class ModelClientFactory(
    HttpClient http, RetryPolicy policy, Action<string> warn, string? rateDir = null, TimeProvider? time = null, PoolSettings? pool = null,
    Action<string>? note = null, string? session = null)
{
    public IModelClient Create(ProviderSettings settings, string apiKey)
    {
        IWireFormat wire = settings.Api switch
        {
            ProviderApi.Anthropic => new AnthropicWireFormat(),
            ProviderApi.OpenAi => new OpenAiWireFormat(),
            _ => throw new NotSupportedException(settings.Api.ToString()),
        };
        var held = policy with { GiveUpAfter = (pool ?? new PoolSettings()).SwitchAfter };
        IModelClient Client(ProviderSettings s, bool single) =>
            new ProviderModelClient(s, apiKey, wire, new ProviderHttp(http, single ? held : policy, Task.Delay, warn), new PriceTableCost(s.Price, time), session, note ?? warn);

        // An order of several upstreams is where a fallback can lose the prompt cache.
        IModelClient client = settings.Routing?["order"] is JsonArray { Count: > 1 }
            ? new StickyUpstream(settings, Client, note ?? warn)
            : Client(settings, false);
        if (rateDir is null)
        {
            return client;
        }

        var limiter = new RateLimiter(Path.Combine(rateDir, FileGate.Safe(settings.Name) + ".bin"), settings, time ?? TimeProvider.System, Task.Delay, warn);
        return limiter.Active ? new RateLimitedModelClient(client, limiter, settings.TpmCountsCached) : client;
    }
}
