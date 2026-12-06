using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Models;

namespace Vise.Providers.Http;

/// <summary>
/// Posts one JSON request with retries: rate limits and overload wait, server and transport errors retry, account limits
/// fail at once; with <see cref="RetryPolicy.GiveUpAfter"/> the provider is given up after that many failures in a row.
/// </summary>
internal sealed partial class ProviderHttp(HttpClient http, RetryPolicy policy, Func<TimeSpan, CancellationToken, Task> delay, Action<string> warn)
{
    public async Task<JsonObject> PostAsync(string provider, Func<HttpRequestMessage> createRequest, CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;
        var serverErrors = 0;
        for (var attempt = 1; ; attempt++)
        {
            using var request = createRequest();
            HttpStatusCode status;
            string text;
            TimeSpan? retryAfter;
            try
            {
                using var response = await http.SendAsync(request, cancellationToken);
                status = response.StatusCode;
                text = await response.Content.ReadAsStringAsync(cancellationToken);
                retryAfter = response.Headers.RetryAfter?.Delta
                    ?? (response.Headers.RetryAfter?.Date is { } at ? at - DateTimeOffset.UtcNow : null);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                GiveUpAfter(attempt, $"{provider}: transport error ({e.Message})");
                if (++serverErrors > policy.ServerErrorRetries)
                {
                    throw new ProviderException($"{provider}: transport error after {serverErrors} tries: {e.Message}");
                }

                waited += await WaitAsync(policy.Backoff(serverErrors), $"{provider}: transport error ({e.Message})", cancellationToken);
                continue;
            }

            if (status == HttpStatusCode.OK)
            {
                return JsonNode.Parse(text) as JsonObject ?? throw new ProviderException($"{provider}: the reply is not a JSON object");
            }

            var code = (int)status;
            var label = $"{provider}: HTTP {code} {Truncate(text, 200)}";
            if (code is 401 or 402 or 403)
            {
                throw new ProviderException($"{label} (account refused, not retried)", ProviderFailure.Account);
            }

            if (code is 429 or 503 or 529)
            {
                if (IsAccountLimit(text))
                {
                    throw new ProviderException($"{label} (account limit, not retried)", ProviderFailure.Account);
                }

                GiveUpAfter(attempt, label);
                var pause = retryAfter is { } ra && ra > TimeSpan.Zero ? ra : policy.Backoff(attempt);
                if (waited + pause > policy.RateLimitBudget)
                {
                    throw new ProviderException($"{label}: still limited after {waited.TotalSeconds:0} s of waiting");
                }

                waited += await WaitAsync(pause, label, cancellationToken);
                continue;
            }

            if (code is 500 or 502 or 504)
            {
                GiveUpAfter(attempt, label);
                if (++serverErrors <= policy.ServerErrorRetries)
                {
                    waited += await WaitAsync(policy.Backoff(serverErrors), label, cancellationToken);
                    continue;
                }
            }

            throw new ProviderException(label);
        }
    }

    // Every attempt so far failed: it is the count of failures in a row.
    private void GiveUpAfter(int failures, string last)
    {
        if (policy.GiveUpAfter > 0 && failures >= policy.GiveUpAfter)
        {
            throw new ProviderException($"{last}: {failures} failed requests in a row");
        }
    }

    private async Task<TimeSpan> WaitAsync(TimeSpan pause, string why, CancellationToken cancellationToken)
    {
        warn($"{why}: waiting {pause.TotalSeconds:0} s");
        await delay(pause, cancellationToken);
        return pause;
    }

    // A per-minute quota frees up within a minute: it is a rate limit, not an account limit.
    private static bool IsAccountLimit(string body) =>
        !PerMinute().IsMatch(body) && AccountLimit().IsMatch(body);

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];

    [GeneratedRegex("PerMinute|per minute", RegexOptions.IgnoreCase)]
    private static partial Regex PerMinute();

    [GeneratedRegex("balance|insufficient|quota exceeded|exceeded your (current )?quota|subscription plan|billing", RegexOptions.IgnoreCase)]
    private static partial Regex AccountLimit();

    internal static StringContent JsonContent(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}
