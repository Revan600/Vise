using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pool;
using Vise.Providers.Pricing;
using Vise.Providers.Wire;

namespace Vise.Providers;

/// <param name="rateDir">Where the rate ledgers of providers with limits live; null leaves requests unpaced.</param>
public sealed class ModelClientFactory(HttpClient http, RetryPolicy policy, Action<string> warn, string? rateDir = null, TimeProvider? time = null)
{
    public IModelClient Create(ProviderSettings settings, string apiKey)
    {
        IWireFormat wire = settings.Api switch
        {
            ProviderApi.Anthropic => new AnthropicWireFormat(),
            ProviderApi.OpenAi => new OpenAiWireFormat(),
            _ => throw new NotSupportedException(settings.Api.ToString()),
        };
        IModelClient client = new ProviderModelClient(settings, apiKey, wire, new ProviderHttp(http, policy, Task.Delay, warn), new PriceTableCost(settings.Price));
        if (rateDir is null)
        {
            return client;
        }

        var limiter = new RateLimiter(Path.Combine(rateDir, FileGate.Safe(settings.Name) + ".bin"), settings, time ?? TimeProvider.System, Task.Delay, warn);
        return limiter.Active ? new RateLimitedModelClient(client, limiter, settings.TpmCountsCached) : client;
    }
}
