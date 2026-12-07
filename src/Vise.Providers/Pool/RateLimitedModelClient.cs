using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;

namespace Vise.Providers.Pool;

/// <summary>A model whose requests are paced under its provider's limits.</summary>
internal sealed class RateLimitedModelClient(IModelClient inner, RateLimiter limiter, bool countCached) : IModelClient
{
    // Characters a token holds, about, in code and English: an estimate the provider's count then replaces.
    private const int CharsPerToken = 4;

    public string Provider => inner.Provider;

    public string Model => inner.Model;

    public long WindowTokens => inner.WindowTokens;

    public long MaxOutputTokens => inner.MaxOutputTokens;

    public async Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var reservation = await limiter.ReserveAsync(Estimate(request), cancellationToken);
        var response = await inner.SendAsync(request, cancellationToken);
        var u = response.Usage;
        limiter.Settle(reservation, u.Input + u.CacheWrite + (countCached ? u.CacheRead : 0));
        return response;
    }

    private static long Estimate(ModelRequest request)
    {
        long chars = request.System.Length + request.Tools.Sum(t => t.Description.Length + t.InputSchema.ToJsonString().Length);
        foreach (var message in request.Messages)
        {
            foreach (var block in message.Content)
            {
                chars += block switch
                {
                    TextBlock t => t.Text.Length,
                    ThinkingBlock t => t.Text.Length,
                    ToolUseBlock t => t.Input.ToJsonString().Length,
                    ToolResultBlock t => t.Content.Length,
                    _ => 0,
                };
            }
        }

        return chars / CharsPerToken;
    }
}
