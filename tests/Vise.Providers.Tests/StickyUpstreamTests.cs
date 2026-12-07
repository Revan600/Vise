using System.Text.Json.Nodes;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Pool;

namespace Vise.Providers.Tests;

public sealed class StickyUpstreamTests
{
    // Each request as "order | fallbacks | held".
    private readonly List<string> sent = [];
    private readonly Queue<Func<ModelResponse>> replies = new();
    private readonly List<string> notes = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly ModelRequest Request = new("system", [], []);

    private const string Written = "tenstorrent/fp8 > streamlake/fp8 > pareto-inference/fp8 | True | False";

    private static ProviderSettings Provider() => Settings.OpenAi() with
    {
        Routing = new JsonObject
        {
            ["order"] = new JsonArray("tenstorrent/fp8", "streamlake/fp8", "pareto-inference/fp8"),
            ["allow_fallbacks"] = true,
            ["quantizations"] = new JsonArray("fp8"),
        },
    };

    private sealed class Upstream(StickyUpstreamTests test, ProviderSettings settings, bool single) : IModelClient
    {
        public string Provider => settings.Name;

        public string Model => settings.Model;

        public Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            var routing = settings.Routing!;
            test.sent.Add($"{string.Join(" > ", routing["order"]!.AsArray().Select(t => t!.GetValue<string>()))} | {routing["allow_fallbacks"]!.GetValue<bool>()} | {single}");
            Assert.Equal("fp8", routing["quantizations"]![0]!.GetValue<string>());
            return Task.FromResult(test.replies.Dequeue()());
        }
    }

    private StickyUpstream Client() => new(Provider(), (s, single) => new Upstream(this, s, single), notes.Add);

    private static Func<ModelResponse> Served(string name, long prompt = 10) =>
        () => new ModelResponse([], StopReason.EndTurn, new TokenUsage(prompt, 0, 0, 1, 0), null, name, null);

    private static readonly Dictionary<string, long> Windows = new()
    {
        ["tenstorrent/fp8"] = 1_000_000, ["streamlake/fp8"] = 131_072, ["pareto-inference/fp8"] = 262_144,
    };

    private StickyUpstream Windowed(long written = 0) =>
        new(Provider() with { UpstreamWindows = Windows, WindowTokens = written, MaxTokens = 32_000 }, (s, single) => new Upstream(this, s, single), notes.Add);

    private static Func<ModelResponse> Fails(ProviderFailure failure) => () => throw new ProviderException("HTTP 503", failure);

    [Fact]
    public async Task After_a_reply_requests_name_only_the_upstream_that_gave_it()
    {
        replies.Enqueue(Served("Tenstorrent"));
        replies.Enqueue(Served("Tenstorrent"));
        var client = Client();

        await client.SendAsync(Request, Token);
        await client.SendAsync(Request, Token);

        Assert.Equal(Written, sent[0]);
        Assert.Equal("tenstorrent/fp8 | False | True", sent[1]);
        Assert.Equal(["openrouter: the conversation stays with tenstorrent/fp8, which answered it"], notes);
    }

    [Fact]
    public async Task When_the_held_upstream_gives_up_one_request_goes_by_the_written_routing_and_its_answerer_holds_on()
    {
        replies.Enqueue(Served("Pareto Inference"));
        replies.Enqueue(Fails(ProviderFailure.Transient));
        replies.Enqueue(Served("StreamLake"));
        replies.Enqueue(Served("StreamLake"));
        var client = Client();

        for (var i = 0; i < 3; i++)
        {
            await client.SendAsync(Request, Token);
        }

        Assert.Equal("pareto-inference/fp8 | False | True", sent[1]);
        Assert.Equal(Written, sent[2]);
        Assert.Equal("streamlake/fp8 | False | True", sent[3]);
        Assert.Contains(notes, n => n.StartsWith("openrouter: pareto-inference/fp8 gave up (HTTP 503)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_account_failure_is_no_reason_to_move()
    {
        replies.Enqueue(Served("Tenstorrent"));
        replies.Enqueue(Fails(ProviderFailure.Account));
        var client = Client();
        await client.SendAsync(Request, Token);

        var failure = await Assert.ThrowsAsync<ProviderException>(() => client.SendAsync(Request, Token));

        Assert.Equal(ProviderFailure.Account, failure.Failure);
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task An_order_written_in_capitals_still_names_the_answerer()
    {
        replies.Enqueue(Served("Pareto Inference"));
        replies.Enqueue(Served("Pareto Inference"));
        var settings = Provider();
        settings.Routing!["order"] = new JsonArray("Tenstorrent/fp8", "Pareto-Inference/fp8");
        var client = new StickyUpstream(settings, (s, single) => new Upstream(this, s, single), notes.Add);

        await client.SendAsync(Request, Token);
        await client.SendAsync(Request, Token);

        Assert.Equal("Pareto-Inference/fp8 | False | True", sent[1]);
    }

    [Fact]
    public async Task An_answerer_not_in_the_order_leaves_the_written_routing()
    {
        replies.Enqueue(Served("Elsewhere"));
        replies.Enqueue(Served("Elsewhere"));
        var client = Client();

        await client.SendAsync(Request, Token);
        await client.SendAsync(Request, Token);

        Assert.Equal([Written, Written], sent);
        Assert.Equal(["openrouter: Elsewhere answered but is not in routing.order; requests keep the written routing"], notes);
    }

    [Fact]
    public async Task The_window_is_the_held_upstream_s_and_before_one_is_held_the_first_s()
    {
        replies.Enqueue(Served("StreamLake"));
        var client = Windowed();
        Assert.Equal(1_000_000, client.WindowTokens);

        await client.SendAsync(Request, Token);

        Assert.Equal(131_072, client.WindowTokens);
        Assert.Equal(500_000, Windowed(written: 500_000).WindowTokens);
    }

    [Fact]
    public async Task A_request_by_the_whole_order_leaves_out_upstreams_the_prompt_no_longer_fits()
    {
        replies.Enqueue(Served("Elsewhere", prompt: 150_000));
        replies.Enqueue(Served("Elsewhere", prompt: 150_000));
        var client = Windowed();

        await client.SendAsync(Request, Token);
        await client.SendAsync(Request, Token);

        Assert.Equal(Written, sent[0]);
        Assert.Equal("tenstorrent/fp8 > pareto-inference/fp8 | True | False", sent[1]);
        Assert.Contains("openrouter: streamlake/fp8 left out of the order: their windows are under 182000 tokens (the prompt and an answer)", notes);
    }

    [Fact]
    public void A_client_has_the_window_its_provider_settings_give()
    {
        var factory = new ModelClientFactory(new HttpClient(), new Http.RetryPolicy(), _ => { });

        Assert.Equal(1_000_000, factory.Create(Provider() with { WindowTokens = 1_000_000 }, "key").WindowTokens);
        Assert.Equal(131_072, factory.Create(Settings.OpenAi() with { WindowTokens = 131_072 }, "key").WindowTokens);
        Assert.Equal(0, factory.Create(Settings.OpenAi(), "key").WindowTokens);
    }

    [Fact]
    public void Only_an_order_of_several_upstreams_is_held()
    {
        var factory = new ModelClientFactory(new HttpClient(), new Http.RetryPolicy(), _ => { });
        var single = Provider() with { Routing = new JsonObject { ["order"] = new JsonArray("tenstorrent/fp8") } };

        Assert.IsType<StickyUpstream>(factory.Create(Provider(), "key"));
        Assert.IsNotType<StickyUpstream>(factory.Create(single, "key"));
        Assert.IsNotType<StickyUpstream>(factory.Create(Settings.OpenAi(), "key"));
    }
}
