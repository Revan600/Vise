using System.Text.Json.Nodes;
using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Pool;

/// <summary>
/// Keeps a conversation on the OpenRouter upstream that answered it. Another upstream has none of its prompt cached, so
/// OpenRouter's fallback after a failed request sends the whole prompt anew: in a recorded run one step served by the
/// second upstream sent 99k tokens at the full price, the cost of a dozen cached steps. After a reply the routing names
/// only the upstream that gave it, without fallbacks; once that upstream gives up (the pool's <c>switchAfter</c> failures
/// in a row), the next request goes by the written routing and the conversation stays with whoever answers it.
/// </summary>
/// <param name="create">A client for these settings; true for one held to a single upstream.</param>
internal sealed class StickyUpstream(ProviderSettings settings, Func<ProviderSettings, bool, IModelClient> create, Action<string> note)
    : IModelClient
{
    private readonly IModelClient open = create(settings, false);
    private (string Tag, IModelClient Client)? pinned;
    private bool unmatched;

    public string Provider => settings.Name;

    public string Model => settings.Model;

    public long WindowTokens => settings.WindowTokens;

    public async Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        if (pinned is { } pin)
        {
            try
            {
                return await pin.Client.SendAsync(request, cancellationToken);
            }
            catch (ProviderException e) when (e.Failure == ProviderFailure.Transient)
            {
                pinned = null;
                note($"openrouter: {pin.Tag} gave up ({e.Message}); the next request may go to another upstream");
            }
        }

        var response = await open.SendAsync(request, cancellationToken);
        Pin(response.ServedBy);
        return response;
    }

    private void Pin(string? servedBy)
    {
        if (servedBy is null)
        {
            return;
        }

        if (Tag(servedBy) is not { } tag)
        {
            if (!unmatched)
            {
                unmatched = true;
                note($"openrouter: {servedBy} answered but is not in routing.order; requests keep the written routing");
            }

            return;
        }

        var routing = settings.Routing!.DeepClone().AsObject();
        routing["order"] = new JsonArray(tag);
        routing["allow_fallbacks"] = false;
        pinned = (tag, create(settings with { Routing = routing }, true));
        note($"openrouter: the conversation stays with {tag}, which answered it");
    }

    // OpenRouter names the upstream that answered ("Pareto Inference"); the order names it by slug and variant
    // ("pareto-inference/fp8"). Of several variants of one upstream, the first in the order is taken.
    private string? Tag(string servedBy)
    {
        var slug = servedBy.Trim().ToLowerInvariant().Replace(' ', '-');
        return (settings.Routing?["order"] as JsonArray)?.Select(t => t?.ToString())
            .FirstOrDefault(t => t is not null && t.Split('/')[0] == slug);
    }
}
