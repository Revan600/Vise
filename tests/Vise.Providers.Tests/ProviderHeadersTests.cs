using System.Net;
using System.Text.RegularExpressions;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;

namespace Vise.Providers.Tests;

public sealed class ProviderHeadersTests
{
    [Fact]
    public void Placeholders_are_filled_and_other_text_stays()
    {
        Assert.Equal("run vise-abc", ProviderHeaders.Expand("run {session}", "vise-abc"));
        Assert.Equal("plain", ProviderHeaders.Expand("plain", "vise-abc"));
        Assert.Matches(new Regex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$"), ProviderHeaders.Expand("{guid}", null));
        Assert.NotEqual(ProviderHeaders.Expand("{guid}", null), ProviderHeaders.Expand("{guid}", null));
        Assert.Matches(new Regex("^[0-9a-f]{16}$"), ProviderHeaders.Expand("{random}", null));
        Assert.Matches(new Regex("^[0-9a-f]{8}$"), ProviderHeaders.Expand("{random:8}", null));
        Assert.Matches(new Regex("^[0-9a-f]{64}$"), ProviderHeaders.Expand("{random:99}", null));
        Assert.Equal("", ProviderHeaders.Expand("{session}", null));
    }

    [Fact]
    public void A_session_keeps_its_id_and_another_session_has_its_own()
    {
        var one = Path.Combine(Path.GetTempPath(), "sessions", "one");

        Assert.Equal(ProviderHeaders.SessionId(one), ProviderHeaders.SessionId(one + Path.DirectorySeparatorChar + "."));
        Assert.NotEqual(ProviderHeaders.SessionId(one), ProviderHeaders.SessionId(Path.Combine(Path.GetTempPath(), "sessions", "two")));
        Assert.Matches(new Regex("^vise-[0-9a-f]{12}$"), ProviderHeaders.SessionId(one));
    }

    private sealed class Capture : HttpMessageHandler
    {
        public List<string> Sessions { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sessions.Add(string.Join(",", request.Headers.GetValues("x-opencode-session")));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"finish_reason":"stop","message":{"content":"ok"}}],"usage":{"prompt_tokens":5,"completion_tokens":1}}"""),
            });
        }
    }

    [Fact]
    public async Task Every_request_of_a_session_carries_the_session_id_the_header_asks_for()
    {
        var capture = new Capture();
        var settings = Settings.OpenAi() with { Headers = new() { ["x-opencode-session"] = "{session}" } };
        var client = new ModelClientFactory(new HttpClient(capture), new Http.RetryPolicy(), _ => { }, session: "vise-0123456789ab").Create(settings, "key");

        await client.SendAsync(new ModelRequest("sys", [], [ChatMessage.UserText("q")]), TestContext.Current.CancellationToken);
        await client.SendAsync(new ModelRequest("sys", [], [ChatMessage.UserText("q")]), TestContext.Current.CancellationToken);

        Assert.Equal(["vise-0123456789ab", "vise-0123456789ab"], capture.Sessions);
    }
}
