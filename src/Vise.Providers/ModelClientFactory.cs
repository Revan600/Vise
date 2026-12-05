using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pricing;
using Vise.Providers.Wire;

namespace Vise.Providers;

public sealed class ModelClientFactory(HttpClient http, RetryPolicy policy, Action<string> warn)
{
    public IModelClient Create(ProviderSettings settings, string apiKey)
    {
        IWireFormat wire = settings.Api switch
        {
            ProviderApi.Anthropic => new AnthropicWireFormat(),
            ProviderApi.OpenAi => new OpenAiWireFormat(),
            _ => throw new NotSupportedException(settings.Api.ToString()),
        };
        return new ProviderModelClient(settings, apiKey, wire, new ProviderHttp(http, policy, Task.Delay, warn), new PriceTableCost(settings.Price));
    }
}
