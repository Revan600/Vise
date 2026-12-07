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
/// <para>
/// The window is the held upstream's (before one is held, the first of the order's), not the smallest of the order; a
/// request by the whole order leaves out the upstreams whose window the prompt and its answer no longer fit.
/// </para>
/// </summary>
/// <param name="create">A client for these settings; true for one held to a single upstream.</param>
internal sealed class StickyUpstream(ProviderSettings settings, Func<ProviderSettings, bool, IModelClient> create, Action<string> note)
    : IModelClient
{
    private readonly IModelClient open = create(settings, false);
    private (string Tag, IModelClient Client)? pinned;
    private bool unmatched;

    // The order narrowed to the upstreams the prompt still fits, and the client for it; null while all of them fit.
    private (string Key, IModelClient Client)? narrowed;

    // The tokens of the last prompt: the next one is at least as long.
    private long lastPrompt;

    public string Provider => settings.Name;

    public string Model => settings.Model;

    public long MaxOutputTokens => settings.MaxTokens;

    public long WindowTokens
    {
        get
        {
            var tag = pinned?.Tag ?? Order().FirstOrDefault();
            var upstream = tag is not null && settings.UpstreamWindows?.TryGetValue(tag, out var known) == true ? known : 0;
            // A window the user wrote is a limit too: the smaller of the known ones holds.
            return upstream > 0 && settings.WindowTokens > 0 ? Math.Min(upstream, settings.WindowTokens) : Math.Max(upstream, settings.WindowTokens);
        }
    }

    public async Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        if (pinned is { } pin)
        {
            try
            {
                return Seen(await pin.Client.SendAsync(request, cancellationToken));
            }
            catch (ProviderException e) when (e.Failure == ProviderFailure.Transient)
            {
                pinned = null;
                note($"openrouter: {pin.Tag} gave up ({e.Message}); the next request may go to another upstream");
            }
        }

        var response = Seen(await Open().SendAsync(request, cancellationToken));
        Pin(response.ServedBy);
        return response;
    }

    private ModelResponse Seen(ModelResponse response)
    {
        var u = response.Usage;
        lastPrompt = u.Input + u.CacheRead + u.CacheWrite;
        return response;
    }

    // The whole order, without the upstreams whose window the last prompt and an answer of maxTokens would overflow; all
    // of them when none is left, so the provider's own answer says why.
    private IModelClient Open()
    {
        var needed = lastPrompt + settings.MaxTokens;
        var order = Order();
        var small = order.Where(t => settings.UpstreamWindows?.TryGetValue(t, out var window) == true && window < needed).ToList();
        if (lastPrompt == 0 || small.Count == 0 || small.Count == order.Count)
        {
            return open;
        }

        var key = string.Join(",", small);
        if (narrowed is not { } n || n.Key != key)
        {
            var routing = settings.Routing!.DeepClone().AsObject();
            routing["order"] = new JsonArray([.. order.Except(small).Select(t => (JsonNode)t)]);
            narrowed = (key, create(settings with { Routing = routing }, false));
            note($"openrouter: {string.Join(", ", small)} left out of the order: their windows are under {needed} tokens (the prompt and an answer)");
        }

        return narrowed.Value.Client;
    }

    private List<string> Order() =>
        [.. (settings.Routing?["order"] as JsonArray)?.Select(t => t?.ToString() ?? "").Where(t => t.Length > 0) ?? []];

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
            .FirstOrDefault(t => t is not null && string.Equals(t.Split('/')[0], slug, StringComparison.OrdinalIgnoreCase));
    }
}
