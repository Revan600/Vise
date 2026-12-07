using System.Net;
using System.Text;
using System.Text.Json;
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
    /// <param name="fault">What makes a whole reply unusable, or null: such a reply is retried as a server error.</param>
    public async Task<JsonObject> PostAsync(
        string provider, Func<HttpRequestMessage> createRequest, CancellationToken cancellationToken, Func<JsonObject, string?>? fault = null)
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
            // HttpIOException (a reply cut off while read) is an IOException.
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                GiveUpAfter(attempt, $"{provider}: transport error ({e.Message})");
                if (++serverErrors > policy.ServerErrorRetries)
                {
                    throw new ProviderException($"{provider}: transport error after {serverErrors} tries: {e.Message}");
                }

                waited += await WaitAsync(policy.Backoff(serverErrors), $"{provider}: transport error ({e.Message})", cancellationToken);
                continue;
            }

            var code = (int)status;
            string? unusable = null;
            if (status == HttpStatusCode.OK)
            {
                switch (Reply(text))
                {
                    case (JsonObject body, null):
                        if (fault?.Invoke(body) is not { } problem)
                        {
                            return body;
                        }

                        // The server answered, but with nothing to go on: its failure, retried as one.
                        unusable = problem;
                        code = 502;
                        break;
                    case (_, { } embedded):
                        // Some gateways answer 200 with the upstream's error in the body: it is that error.
                        code = embedded;
                        break;
                }
            }

            var label = unusable is not null
                ? $"{provider}: unusable reply ({unusable})"
                : $"{provider}: HTTP {code}{(status == HttpStatusCode.OK ? " (in a 200 reply)" : "")} {Truncate(text, 200)}";
            if (code is 401 or 402 or 403)
            {
                throw new ProviderException($"{label} (account refused, not retried)", ProviderFailure.Account);
            }

            if (code is 400 or 413 or 422 && ErrorMessage(text) is var said && TooLong().IsMatch(said))
            {
                var window = Window(said);
                throw new ProviderException($"{label} (over the context window{(window is { } w ? $" of {w} tokens" : "")}, not retried)", ProviderFailure.ContextTooLong)
                {
                    ContextWindow = window,
                };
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

    // A 200 reply: its object, or the HTTP code of the error it carries (502 for one cut off or with no code).
    private static (JsonObject? Body, int? Error) Reply(string text)
    {
        JsonObject? body;
        try
        {
            body = JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return (null, 502);
        }

        if (body is null)
        {
            return (null, 502);
        }

        if (body["error"] is not { } error)
        {
            return (body, null);
        }

        var code = error is JsonObject o ? o["code"] : null;
        return (null, code is JsonValue v && v.TryGetValue<int>(out var n) && n is >= 400 and < 600 ? n
            : code is JsonValue t && t.TryGetValue<string>(out var c) && int.TryParse(c, out var m) && m is >= 400 and < 600 ? m
            : 502);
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

    // Z.ai (Zhipu) business codes of an account limit rather than a request rate: no balance (1113), the daily limit
    // (1304), the plan period's limit (1308), a plan or key not usable (1309, 1310), a model the plan does not include
    // (1311, seen 2026-11-29). Their messages may be Chinese, or say only "limit reached".
    private static readonly HashSet<string> QuotaCodes = ["1113", "1304", "1308", "1309", "1310", "1311"];

    // Z.ai codes of a request rate, waited out: too many requests at once (1302), too often (1303), the service busy
    // (1305). Their Chinese messages also say "limit reached" (已达到上限).
    private static readonly HashSet<string> RateCodes = ["1302", "1303", "1305"];

    // A per-minute quota, a concurrency or a request-rate limit frees up soon: it is a rate limit, not an account limit.
    private static bool IsAccountLimit(string body) =>
        !PerMinute().IsMatch(body) && ErrorCode(body) is var code && !(code is not null && RateCodes.Contains(code))
        && (code is not null && QuotaCodes.Contains(code) || AccountLimit().IsMatch(body));

    // The provider's own error code: {"error":{"code":...}}, {"code":...}, or Gemini's [{"error":{...}}].
    private static string? ErrorCode(string body)
    {
        try
        {
            var node = JsonNode.Parse(body);
            var root = (node as JsonArray)?.FirstOrDefault() as JsonObject ?? node as JsonObject;
            var error = root?["error"] as JsonObject ?? root;
            return error?["code"] is JsonValue value ? value.ToString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];

    // The error's own message when the body is JSON ({"error":{"message":...}}): its text as written, escapes undone.
    private static string ErrorMessage(string text)
    {
        try
        {
            var body = JsonNode.Parse(text) as JsonObject;
            var error = body?["error"];
            var message = error is JsonObject inner ? inner["message"] : error ?? body?["message"];
            return message is JsonValue value && value.TryGetValue<string>(out var said) ? said : text;
        }
        catch (JsonException)
        {
            return text;
        }
    }

    // The limit a provider names, never the tokens it says were asked for ("maximum context length is 131072 tokens.
    // However, you requested 140000 tokens (108000 in the messages, 32000 in the completion)").
    private static long? Window(string text)
    {
        foreach (var pattern in (ReadOnlySpan<Regex>)[ContextLength(), AboveMaximum(), TokensAllowed()])
        {
            if (pattern.Match(text) is { Success: true } m && long.TryParse(m.Groups[1].Value.Replace(",", "", StringComparison.Ordinal), out var window))
            {
                return window;
            }
        }

        return null;
    }

    // OpenAI and compatible servers (vLLM, DeepSeek), OpenRouter, Anthropic and Gemini, as their errors read.
    [GeneratedRegex(@"context[ _]length[ _]exceeded|maximum context length|context window|prompt is too long|input is too long|exceeds the maximum number of tokens|too many tokens|reduce the length of the messages", RegexOptions.IgnoreCase)]
    private static partial Regex TooLong();

    // OpenAI, OpenRouter, vLLM, DeepSeek: "maximum context length is 131072 tokens".
    [GeneratedRegex(@"maximum context length is (\d[\d,]*)", RegexOptions.IgnoreCase)]
    private static partial Regex ContextLength();

    // Anthropic: "prompt is too long: 215000 tokens > 200000 maximum".
    [GeneratedRegex(@">\s*(\d[\d,]*)\s*maximum", RegexOptions.IgnoreCase)]
    private static partial Regex AboveMaximum();

    // Gemini: "exceeds the maximum number of tokens allowed (1048576)".
    [GeneratedRegex(@"maximum number of tokens allowed \((\d[\d,]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex TokensAllowed();

    [GeneratedRegex("PerMinute|per minute|每分钟|并发|频率|速率", RegexOptions.IgnoreCase)]
    private static partial Regex PerMinute();

    [GeneratedRegex("balance|insufficient|quota exceeded|exceeded your (current )?quota|does not (yet )?include access|subscription plan|billing|余额|欠费|已达到|上限", RegexOptions.IgnoreCase)]
    private static partial Regex AccountLimit();

    internal static StringContent JsonContent(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}
