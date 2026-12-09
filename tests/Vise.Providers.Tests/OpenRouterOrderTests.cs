using System.Net;
using System.Text.Json.Nodes;
using Vise.Config;
using Vise.Config.Providers;
using Vise.Providers.Pool;

namespace Vise.Providers.Tests;

public sealed class OpenRouterOrderTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("vise-order-").FullName;
    private readonly Clock clock = new();
    private readonly List<string> notes = [];
    private readonly Handler handler = new();

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        public List<string?> Keys { get; } = [];

        public bool Down { get; set; }

        public string Body { get; set; } = Endpoints;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            Keys.Add(request.Headers.Authorization?.ToString());
            return Down
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("offline"))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) });
        }
    }

    // Prices are USD a token. Per million: cheap-cache 1 in / 0.1 cache / 2 out; no-cache 0.5 / - / 2;
    // fp4 is filtered by quantization, no-tools by parameters, pricey by max_price, down by its status.
    private const string Endpoints = """
        {"data":{"endpoints":[
          {"tag":"no-cache","status":0,"context_length":131072,"quantization":"fp8","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.0000005","completion":"0.000002"},
           "throughput_last_30m":{"p50":150},"latency_last_30m":{"p50":400}},
          {"tag":"cheap-cache/fp8","context_length":1048576,"quantization":"fp8","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.000001","completion":"0.000002","input_cache_read":"0.0000001"},
           "throughput_last_30m":{"p50":50},"latency_last_30m":{"p50":900}},
          {"tag":"down","status":-5,"quantization":"fp8","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.0000001","completion":"0.0000001","input_cache_read":"0.00000001"}},
          {"tag":"fp4","quantization":"fp4","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.0000001","completion":"0.0000001"}},
          {"tag":"no-tools","quantization":"fp8","supported_parameters":["reasoning"],"pricing":{"prompt":"0.0000001","completion":"0.0000001"}},
          {"tag":"pricey","quantization":"fp8","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.000009","completion":"0.000002"}}
        ]}}
        """;

    private OpenRouterOrder Order() => new(new HttpClient(handler), dir, clock, notes.Add);

    private static ProviderSettings Provider(JsonObject? profile) => new()
    {
        Name = "or", Api = ProviderApi.OpenAi, Url = "https://openrouter.test/api/v1/chat/completions", Model = "vendor/model",
        Thinking = ThinkingStyle.OpenRouter,
        Routing = new JsonObject
        {
            ["order"] = new JsonArray("written"),
            ["quantizations"] = new JsonArray("fp8"),
            ["max_price"] = new JsonObject { ["prompt"] = 5.0, ["completion"] = 5.0 },
            ["autoOrder"] = new JsonObject { ["refreshHours"] = 24, ["profile"] = profile },
        },
    };

    private static JsonObject Profile(double cacheRead) => new() { ["cacheRead"] = cacheRead, ["input"] = 1.0, ["output"] = 0.1 };

    private static string[] OrderOf(ProviderSettings settings) => [.. settings.Routing!["order"]!.AsArray().Select(t => t!.GetValue<string>())];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Endpoints_are_ranked_by_the_profile_after_the_routing_filters()
    {
        // Mostly cache reads: 10 x 0.1 + 1 + 0.2 = 2.2 against 10 x 0.5 + 0.5 + 0.2 = 5.7.
        var cacheHeavy = await Order().ApplyAsync(Provider(Profile(10)), Token);
        Assert.Equal(["cheap-cache/fp8", "no-cache"], OrderOf(cacheHeavy));
        Assert.Null(cacheHeavy.Routing!["autoOrder"]);
        Assert.Equal("https://openrouter.test/api/v1/models/vendor/model/endpoints", Assert.Single(handler.Urls));
        Assert.Null(Assert.Single(handler.Keys));
    }

    [Fact]
    public async Task The_prices_are_asked_with_the_provider_key_when_there_is_one()
    {
        await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, "keyed"), clock, notes.Add).ApplyAsync(Provider(Profile(10)), Token, "sk-test");

        Assert.Equal("Bearer sk-test", Assert.Single(handler.Keys));
    }

    [Fact]
    public async Task Without_cache_reads_the_cheaper_input_wins()
    {
        var settings = await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, "other"), clock, notes.Add).ApplyAsync(Provider(Profile(0)), Token);

        Assert.Equal(["no-cache", "cheap-cache/fp8"], OrderOf(settings));
    }

    // The fast no-cache upstream costs 5.7 a run against 2.2 for the slow cheap-cache one: 2.6 times as much.
    [Theory]
    [InlineData("throughput", 2.0, "no-cache", "by throughput within 2 over the cheapest run: no-cache $5.7 window 131072 150 tok/s > cheap-cache/fp8 $2.2 window 1048576 50 tok/s")]
    [InlineData("throughput", 0.5, "cheap-cache/fp8", "cheap-cache/fp8 $2.2 window 1048576 50 tok/s")]
    [InlineData("latency", 2.0, "no-cache", "no-cache $5.7 window 131072 400 ms")]
    [InlineData("cost", 2.0, "cheap-cache/fp8", "cheap-cache/fp8 $2.2 window 1048576 > no-cache $5.7 window 131072")]
    public async Task By_speed_the_fastest_within_the_price_slack_leads_and_the_rest_follow_by_price(string by, double slack, string first, string noted)
    {
        var settings = Provider(Profile(10));
        settings.Routing!["autoOrder"]!["by"] = by;
        settings.Routing["autoOrder"]!["priceSlack"] = slack;

        var ordered = await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, $"{by}-{slack}"), clock, notes.Add).ApplyAsync(settings, Token);

        Assert.Equal(first, OrderOf(ordered)[0]);
        Assert.Equal(2, OrderOf(ordered).Length);
        Assert.Contains(noted, Assert.Single(notes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("throughput", null)]
    [InlineData("speed", 0.2)]
    [InlineData("latency", -0.1)]
    public async Task Ranking_by_speed_needs_a_price_slack_and_a_known_criterion(string by, double? slack)
    {
        var settings = Provider(Profile(10));
        settings.Routing!["autoOrder"]!["by"] = by;
        if (slack is { } s)
        {
            settings.Routing["autoOrder"]!["priceSlack"] = s;
        }

        await Assert.ThrowsAsync<ConfigException>(() => Order().ApplyAsync(settings, Token));
    }

    [Fact]
    public async Task An_ignored_upstream_is_left_out_by_its_slug_or_its_tag_in_any_case()
    {
        ProviderSettings Ignoring(string entry)
        {
            var settings = Provider(Profile(10));
            settings.Routing!["ignore"] = new JsonArray(entry);
            return settings;
        }

        var bySlug = await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, "slug"), clock, notes.Add).ApplyAsync(Ignoring("cheap-cache"), Token);
        var byTag = await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, "tag"), clock, notes.Add).ApplyAsync(Ignoring("NO-CACHE"), Token);

        Assert.Equal(["no-cache"], OrderOf(bySlug));
        Assert.Equal(["cheap-cache/fp8"], OrderOf(byTag));
        Assert.Equal("cheap-cache", bySlug.Routing!["ignore"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task An_ignored_upstream_matches_provider_name_and_is_stripped_from_the_fallback_order()
    {
        handler.Body = """
            {"data":{"endpoints":[
              {"tag":"slow-host/us/flex","provider_name":"Slow Host","quantization":"fp8","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.0000001","completion":"0.0000001"}},
              {"tag":"good-one/fp8","provider_name":"Good One","quantization":"fp8","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.000001","completion":"0.000002"}}
            ]}}
            """;
        var byDisplayName = Provider(Profile(10));
        byDisplayName.Routing!["ignore"] = new JsonArray("Slow Host");

        var ordered = await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, "display-name"), clock, notes.Add).ApplyAsync(byDisplayName, Token);
        Assert.Equal(["good-one/fp8"], OrderOf(ordered));

        handler.Down = true;
        var offline = Provider(Profile(10));
        offline.Routing!["order"] = new JsonArray("slow-host/fp8", "good-one/fp8");
        offline.Routing["ignore"] = new JsonArray("slow-host");

        var fallback = await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, "offline-ignore"), clock, notes.Add).ApplyAsync(offline, Token);
        Assert.Equal(["good-one/fp8"], OrderOf(fallback));
    }

    [Theory]
    [InlineData(null, new[] { "plain", "thinker" })]
    [InlineData("high", new[] { "thinker" })]
    public async Task Upstreams_without_reasoning_are_left_out_only_when_an_effort_asks_for_it(string? effort, string[] order)
    {
        handler.Body = """
            {"data":{"endpoints":[
              {"tag":"plain","quantization":"fp8","supported_parameters":["tools"],"pricing":{"prompt":"0.0000001","completion":"0.0000001"}},
              {"tag":"thinker","quantization":"fp8","supported_parameters":["tools","reasoning"],"pricing":{"prompt":"0.000001","completion":"0.000002"}}
            ]}}
            """;
        var settings = Provider(Profile(10)) with { Thinking = ThinkingStyle.Auto, Effort = effort };

        var ordered = await new OpenRouterOrder(new HttpClient(handler), Path.Combine(dir, effort ?? "none"), clock, notes.Add).ApplyAsync(settings, Token);

        Assert.Equal(order, OrderOf(ordered));
    }

    [Fact]
    public async Task Two_profiles_of_one_model_keep_their_own_orders()
    {
        var cacheHeavy = await Order().ApplyAsync(Provider(Profile(10)), Token);
        var noCache = await Order().ApplyAsync(Provider(Profile(0)), Token);

        Assert.Equal(["cheap-cache/fp8", "no-cache"], OrderOf(cacheHeavy));
        Assert.Equal(["no-cache", "cheap-cache/fp8"], OrderOf(noCache));
    }

    [Fact]
    public async Task Each_upstream_of_the_order_keeps_its_window_also_from_the_saved_order()
    {
        var settings = Provider(Profile(10));
        var fresh = await Order().ApplyAsync(settings, Token);
        var saved = await Order().ApplyAsync(settings, Token);

        Assert.Equal(1_048_576, fresh.UpstreamWindows!["cheap-cache/fp8"]);
        Assert.Equal(131_072, fresh.UpstreamWindows["no-cache"]);
        Assert.Equal(fresh.UpstreamWindows, saved.UpstreamWindows);
        Assert.Single(handler.Urls);
        Assert.Contains("cheap-cache/fp8 $2.2 window 1048576 > no-cache $5.7 window 131072", Assert.Single(notes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_order_saved_in_the_first_format_is_read_again()
    {
        await Order().ApplyAsync(Provider(Profile(10)), Token);
        foreach (var saved in Directory.GetFiles(dir, "openrouter-order-*.bin"))
        {
            var bytes = File.ReadAllBytes(saved);
            bytes[4] = 1;
            File.WriteAllBytes(saved, bytes);
        }

        await Order().ApplyAsync(Provider(Profile(10)), Token);

        Assert.Equal(2, handler.Urls.Count);
    }

    [Fact]
    public async Task The_order_is_kept_until_it_is_stale()
    {
        await Order().ApplyAsync(Provider(Profile(10)), Token);
        clock.Now += TimeSpan.FromHours(23);
        await Order().ApplyAsync(Provider(Profile(10)), Token);
        Assert.Single(handler.Urls);

        clock.Now += TimeSpan.FromHours(2);
        await Order().ApplyAsync(Provider(Profile(10)), Token);
        Assert.Equal(2, handler.Urls.Count);
    }

    [Fact]
    public async Task Without_a_refresh_period_every_run_reads_the_prices()
    {
        var settings = Provider(Profile(10));
        settings.Routing!["autoOrder"]!.AsObject().Remove("refreshHours");

        await Order().ApplyAsync(settings, Token);
        clock.Now += TimeSpan.FromMinutes(1);
        await Order().ApplyAsync(settings, Token);

        Assert.Equal(2, handler.Urls.Count);
    }

    [Fact]
    public async Task Offline_a_stale_cached_order_stays_and_without_one_the_written_order()
    {
        handler.Down = true;
        Assert.Equal(["written"], OrderOf(await Order().ApplyAsync(Provider(Profile(10)), Token)));

        handler.Down = false;
        await Order().ApplyAsync(Provider(Profile(10)), Token);
        clock.Now += TimeSpan.FromDays(2);
        handler.Down = true;
        Assert.Equal(["cheap-cache/fp8", "no-cache"], OrderOf(await Order().ApplyAsync(Provider(Profile(10)), Token)));
        Assert.Contains(notes, n => n.Contains("cached order", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Auto_order_without_a_profile_is_a_config_error()
    {
        await Assert.ThrowsAsync<ConfigException>(() => Order().ApplyAsync(Provider(null), Token));
    }

    [Fact]
    public async Task A_provider_without_auto_order_is_left_as_written()
    {
        var plain = new ProviderSettings { Name = "p", Api = ProviderApi.OpenAi, Url = "https://x.test/", Model = "m" };

        Assert.Same(plain, await Order().ApplyAsync(plain, Token));
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task Parallel_refreshes_sharing_one_cache_file_do_not_collide()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(async () =>
        {
            var settings = Provider(Profile(10));
            settings.Routing!["autoOrder"]!.AsObject().Remove("refreshHours");
            using var localHandler = new Handler();
            using var http = new HttpClient(localHandler);
            return await new OpenRouterOrder(http, dir, clock, _ => { }).ApplyAsync(settings, Token);
        })));

        Assert.All(results, ordered => Assert.Equal(["cheap-cache/fp8", "no-cache"], OrderOf(ordered)));
    }
}
