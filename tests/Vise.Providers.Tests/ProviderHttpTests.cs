using System.Net;
using Vise.Abstractions.Models;
using Vise.Providers.Http;

namespace Vise.Providers.Tests;

public class ProviderHttpTests
{
    private sealed class ScriptedHandler(params Func<HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(replies[Math.Min(Calls++, replies.Length - 1)]());
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body, TimeSpan? retryAfter = null)
    {
        var message = new HttpResponseMessage(status) { Content = new StringContent(body) };
        if (retryAfter is { } delay)
        {
            message.Headers.RetryAfter = new(delay);
        }

        return message;
    }

    private static (ProviderHttp Http, ScriptedHandler Handler, List<TimeSpan> Waits) Create(params Func<HttpResponseMessage>[] replies)
    {
        var handler = new ScriptedHandler(replies);
        var waits = new List<TimeSpan>();
        var http = new ProviderHttp(new HttpClient(handler), new RetryPolicy(), (d, _) => { waits.Add(d); return Task.CompletedTask; }, _ => { });
        return (http, handler, waits);
    }

    private static HttpRequestMessage Request() => new(HttpMethod.Post, "https://example.test/");

    [Fact]
    public async Task A_rate_limit_waits_as_long_as_the_server_asks_then_succeeds()
    {
        var (http, handler, waits) = Create(
            () => Reply(HttpStatusCode.TooManyRequests, "slow down", TimeSpan.FromSeconds(7)),
            () => Reply(HttpStatusCode.OK, """{"ok":true}"""));

        var body = await http.PostAsync("p", Request, TestContext.Current.CancellationToken);

        Assert.True(body["ok"]!.GetValue<bool>());
        Assert.Equal(2, handler.Calls);
        Assert.Equal([TimeSpan.FromSeconds(7)], waits);
    }

    [Fact]
    public async Task An_account_limit_fails_at_once()
    {
        var (http, handler, _) = Create(() => Reply(HttpStatusCode.TooManyRequests, "insufficient balance"));

        await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", Request, TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Calls);
    }

    // The window, never the tokens asked for: errors as OpenAI, OpenRouter, Anthropic, Gemini and vLLM word them.
    [Theory]
    [InlineData(400, """{"error":{"message":"This model's maximum context length is 128000 tokens. However, your messages resulted in 130000 tokens. Please reduce the length of the messages.","type":"invalid_request_error","param":"messages","code":"context_length_exceeded"}}""", 128_000L)]
    [InlineData(400, """{"error":{"message":"This endpoint's maximum context length is 131072 tokens. However, you requested about 140000 tokens (108000 of text input, 32000 in the output). Please reduce the length of either one.","code":400}}""", 131_072L)]
    [InlineData(400, """{"type":"error","error":{"type":"invalid_request_error","message":"prompt is too long: 215000 tokens > 200000 maximum"}}""", 200_000L)]
    [InlineData(400, """{"error":{"code":400,"message":"The input token count (1100000) exceeds the maximum number of tokens allowed (1048576).","status":"INVALID_ARGUMENT"}}""", 1_048_576L)]
    [InlineData(400, """{"object":"error","message":"This model's maximum context length is 32,768 tokens. However, you requested 33000 tokens (1000 in the messages, 32000 in the completion).","type":"BadRequestError","code":400}""", 32_768L)]
    [InlineData(413, """{"error":"context length exceeded"}""", null)]
    public async Task A_prompt_over_the_window_fails_at_once_with_the_window_the_provider_named(int status, string body, long? window)
    {
        var (http, handler, _) = Create(() => Reply((HttpStatusCode)status, body));

        var failure = await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", Request, TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailure.ContextTooLong, failure.Failure);
        Assert.Equal(window, failure.ContextWindow);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Another_bad_request_is_no_overflow()
    {
        var (http, _, _) = Create(() => Reply(HttpStatusCode.BadRequest, """{"error":{"message":"tools[0].function.name is invalid"}}"""));

        var failure = await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", Request, TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailure.Transient, failure.Failure);
        Assert.Null(failure.ContextWindow);
    }

    [Fact]
    public async Task An_unusable_reply_is_asked_again_like_a_server_error_and_given_up_after_the_limit()
    {
        static string? Fault(System.Text.Json.Nodes.JsonObject body) => body["ok"]!.GetValue<bool>() ? null : "half a reply";
        var (http, handler, waits) = Create(() => Reply(HttpStatusCode.OK, """{"ok":false}"""), () => Reply(HttpStatusCode.OK, """{"ok":true}"""));

        var body = await http.PostAsync("p", Request, TestContext.Current.CancellationToken, Fault);

        Assert.True(body["ok"]!.GetValue<bool>());
        Assert.Equal(2, handler.Calls);
        Assert.Single(waits);

        var held = new ProviderHttp(new HttpClient(new ScriptedHandler(() => Reply(HttpStatusCode.OK, """{"ok":false}"""))),
            new RetryPolicy { GiveUpAfter = 3 }, (_, _) => Task.CompletedTask, _ => { });
        var failure = await Assert.ThrowsAsync<ProviderException>(() => held.PostAsync("p", Request, TestContext.Current.CancellationToken, Fault));
        Assert.Equal(ProviderFailure.Transient, failure.Failure);
        Assert.StartsWith("p: unusable reply (half a reply)", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_per_minute_quota_is_waited_out_even_when_it_says_quota()
    {
        var (http, handler, _) = Create(
            () => Reply(HttpStatusCode.TooManyRequests, "quota exceeded: GenerateRequestsPerMinute"),
            () => Reply(HttpStatusCode.OK, "{}"));

        await http.PostAsync("p", Request, TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Server_errors_are_retried_up_to_the_limit()
    {
        var (http, handler, _) = Create(() => Reply(HttpStatusCode.BadGateway, "bad gateway"));

        await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", Request, TestContext.Current.CancellationToken));
        Assert.Equal(new RetryPolicy().ServerErrorRetries + 1, handler.Calls);
    }

    [Fact]
    public async Task A_client_error_is_not_retried()
    {
        var (http, handler, _) = Create(() => Reply(HttpStatusCode.BadRequest, "bad request"));

        await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", Request, TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("""{"error":{"code":502,"message":"upstream down"}}""")]
    [InlineData("""{"error":{"code":"429","message":"slow down"}}""")]
    [InlineData("""{"error":"overloaded"}""")]
    [InlineData("""{"choices":[{"mess""")]
    public async Task An_error_or_a_cut_reply_inside_a_200_is_retried_like_the_error_it_is(string body)
    {
        var (http, handler, _) = Create(() => Reply(HttpStatusCode.OK, body), () => Reply(HttpStatusCode.OK, """{"ok":true}"""));

        var reply = await http.PostAsync("p", Request, TestContext.Current.CancellationToken);

        Assert.True(reply["ok"]!.GetValue<bool>());
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData("""{"error":{"code":"1308","message":"Usage limit reached for 5 hour. Your limit will reset at 2026-12-07 20:00:00"}}""")]
    [InlineData("""{"error":{"code":1113,"message":"x"}}""")]
    [InlineData("""{"code":1304,"msg":"x"}""")]
    [InlineData("""{"error":{"message":"余额不足，请充值"}}""")]
    [InlineData("""{"error":{"code":"1311","message":"Your current subscription plan does not yet include access to glm-5.4"}}""")]
    public async Task A_zai_quota_code_or_a_chinese_limit_is_an_account_limit_at_once(string body)
    {
        var (http, handler, waits) = Create(() => Reply(HttpStatusCode.TooManyRequests, body));

        var error = await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", Request, TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailure.Account, error.Failure);
        Assert.Equal(1, handler.Calls);
        Assert.Empty(waits);
    }

    [Theory]
    [InlineData("""{"error":{"code":"1302","message":"High concurrency usage of this API, please reduce concurrency"}}""")]
    [InlineData("""{"error":{"code":"1302","message":"并发数已达到上限"}}""")]
    [InlineData("""{"error":{"code":"1303","message":"请求频率已达到上限"}}""")]
    [InlineData("""{"error":{"message":"您的账户已达到速率限制，请您控制请求频率"}}""")]
    public async Task A_zai_rate_code_or_a_chinese_rate_limit_is_waited_out(string body)
    {
        var (http, handler, _) = Create(
            () => Reply(HttpStatusCode.TooManyRequests, body),
            () => Reply(HttpStatusCode.OK, """{"ok":true}"""));

        await http.PostAsync("p", Request, TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task An_account_error_inside_a_200_is_not_retried()
    {
        var (http, handler, _) = Create(() => Reply(HttpStatusCode.OK, """{"error":{"code":402,"message":"no credits"}}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", Request, TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailure.Account, error.Failure);
        Assert.Contains("in a 200 reply", error.Message);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task A_reply_cut_off_while_read_is_a_transport_error()
    {
        var (http, handler, _) = Create(
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) },
            () => Reply(HttpStatusCode.OK, """{"ok":true}"""));

        await http.PostAsync("p", Request, TestContext.Current.CancellationToken);

        Assert.Equal(2, handler.Calls);
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
    }
}
