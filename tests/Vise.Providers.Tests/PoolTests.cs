using System.Net;
using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pool;

namespace Vise.Providers.Tests;

public sealed class PoolTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-pool-").FullName;
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));

    private string Seats => Path.Combine(home, "seats");

    public void Dispose() => Directory.Delete(home, recursive: true);

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private long ticks;

        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override long GetTimestamp() => ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by)
        {
            Now += by;
            ticks += by.Ticks;
        }
    }

    private sealed class Observer : IPoolObserver
    {
        public List<string> Lines { get; } = [];

        public void SeatTaken(string provider, int seat, TimeSpan waited) => Lines.Add($"seat {provider} {seat}");

        public void SeatWaiting(string provider, int seats, TimeSpan waited) => Lines.Add($"wait {provider}");

        public void SeatReleased(string provider, int seat) => Lines.Add($"free {provider} {seat}");

        public void Switched(int atStep, string from, string target, string model, string reason) => Lines.Add($"switch {atStep} {from}>{target}");
    }

    // Answers with a text, or fails as told, and keeps what it was sent.
    private sealed class FakeModel(string provider, ProviderException? failure = null, long window = 0) : IModelClient
    {
        public List<ModelRequest> Requests { get; } = [];

        public string Provider => provider;

        public string Model => provider + "-model";

        public long WindowTokens => window;

        public Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return failure is not null
                ? Task.FromException<ModelResponse>(failure)
                : Task.FromResult(new ModelResponse([new TextBlock(provider)], StopReason.EndTurn, new(1, 0, 0, 1, 0), null, null, null));
        }
    }

    private static ProviderSettings Provider(string name, int weight = 1, int seats = 0, bool reviewOnly = false, bool enabled = true) => new()
    {
        Name = name, Api = ProviderApi.OpenAi, Url = "https://example.test/", Model = name + "-model",
        Weight = weight, MaxConcurrent = seats, ReviewOnly = reviewOnly, Enabled = enabled,
    };

    private ProviderPool Pool(IReadOnlyList<ProviderSettings> providers, int switchAfter = 3, Func<ProviderSettings, string?>? key = null, int seed = 1) =>
        new(new ProviderCatalog(providers, new PoolSettings { SwitchAfter = switchAfter }), key ?? (_ => "k"), Health(), clock, new Random(seed));

    private ProviderHealth Health() => new(Path.Combine(home, "health.bin"), clock);

    [Fact]
    public void A_provider_has_as_many_seats_as_it_allows_and_a_freed_one_is_taken_again()
    {
        var limited = Provider("a", seats: 2);

        using var first = ProviderSeat.TryTake(Seats, limited, "z1");
        var second = ProviderSeat.TryTake(Seats, limited, "z2");

        Assert.Equal([0, 1], new[] { first!.Index, second!.Index });
        Assert.Null(ProviderSeat.TryTake(Seats, limited, "z3"));
        Assert.Equal(["z1", "z2"], ProviderSeat.Holders(Seats).Select(h => h.Run).Order());
        second.Dispose();
        using var third = ProviderSeat.TryTake(Seats, limited, "z3");
        Assert.Equal(1, third!.Index);
    }

    [Fact]
    public void A_seat_given_back_twice_leaves_the_next_holders_note()
    {
        var limited = Provider("a", seats: 1);
        var first = ProviderSeat.TryTake(Seats, limited, "z1")!;
        first.Dispose();
        using var second = ProviderSeat.TryTake(Seats, limited, "z2");

        first.Dispose();

        Assert.Equal(["z2"], ProviderSeat.Holders(Seats).Select(h => h.Run));
    }

    [Fact]
    public void A_seat_whose_note_is_being_read_is_still_taken()
    {
        var limited = Provider("a", seats: 1);
        Directory.CreateDirectory(Seats);
        var note = Path.Combine(Seats, "a-0.holder");
        File.WriteAllText(note, "old");
        using var reader = new FileStream(note, FileMode.Open, FileAccess.Read, FileShare.None);

        using var seat = ProviderSeat.TryTake(Seats, limited, "z1");

        Assert.Equal(0, seat!.Index);
    }

    [Fact]
    public void A_provider_without_a_limit_always_has_a_seat()
    {
        using var seat = ProviderSeat.TryTake(Seats, Provider("free"), "z");

        Assert.Equal(-1, seat!.Index);
        Assert.False(Directory.Exists(Seats));
    }

    [Fact]
    public void A_cool_down_lasts_by_the_kind_of_failure_and_ends()
    {
        var health = Health();
        var pool = new PoolSettings { CooldownMinutes = 15, AccountCooldownMinutes = 60 };
        var now = clock.Now;

        health.Cool("a", ProviderHealth.Until(ProviderFailure.Transient, pool, now), "502");
        health.Cool("b", ProviderHealth.Until(ProviderFailure.Account, pool, now), "balance");
        health.Cool("c", ProviderHealth.Until(ProviderFailure.DayLimit, pool, now), "rpd");

        Assert.Equal(["a", "b", "c"], health.Cooling().Keys.Order());
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 0, 1, 0, TimeSpan.Zero), health.Cooling()["c"].Until);
        clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Equal(["b", "c"], health.Cooling().Keys.Order());
        clock.Advance(TimeSpan.FromMinutes(45));
        Assert.Equal(["c"], health.Cooling().Keys);
    }

    [Fact]
    public void The_pool_leaves_out_disabled_review_only_keyless_and_cooling_providers()
    {
        var pool = Pool(
            [Provider("off", enabled: false), Provider("reviewer", reviewOnly: true), Provider("nokey"), Provider("cool"), Provider("ok")],
            key: p => p.Name == "nokey" ? null : "k");
        Health().Cool("cool", clock.Now.AddMinutes(5), "test");

        Assert.Equal("ok", pool.Pick()!.Settings.Name);
        Assert.False(pool.CanSwitch("ok"));
        Assert.Null(pool.NextAfter("ok", ProviderFailure.Transient, "502"));
        Assert.Null(pool.Pick());
    }

    [Fact]
    public void The_pool_picks_by_weight()
    {
        var picks = Enumerable.Range(0, 400).Select(seed => Pool([Provider("light"), Provider("heavy", weight: 3)], seed: seed).Pick()!.Settings.Name).ToList();

        var heavy = picks.Count(n => n == "heavy");
        Assert.InRange(heavy, 260, 340);
    }

    [Fact]
    public void A_failed_provider_cools_down_and_a_busy_one_does_not()
    {
        var pool = Pool([Provider("a"), Provider("b"), Provider("c")]);

        pool.NextAfter("a", ProviderFailure.Transient, "502");
        pool.NextAfter("b", null, "busy");

        Assert.Equal(["a"], Health().Cooling().Keys);
    }

    [Fact]
    public async Task A_failing_provider_hands_the_same_conversation_to_the_next_one()
    {
        var models = new Dictionary<string, FakeModel>
        {
            ["a"] = new("a", new ProviderException("a: 3 failed requests in a row")),
            ["b"] = new("b"),
        };
        var observer = new Observer();
        var pool = Pool([Provider("a"), Provider("b")]);
        using var client = await Open(new PoolPick(Provider("a"), "k"), pool, models, observer);
        var thinking = new ThinkingBlock("hm", JsonNode.Parse("""{"signature":"a-only"}"""));
        var call = new ToolUseBlock("1", "read", [], JsonNode.Parse("\"sig\""));
        var request = new ModelRequest("s", [], [ChatMessage.UserText("task"), new ChatMessage(ChatRole.Assistant, [thinking, call])]);

        var reply = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("b", ((TextBlock)reply.Content[0]).Text);
        Assert.Equal("b", client.Provider);
        Assert.Equal(["seat a -1", "switch 1 a>b"], observer.Lines);
        Assert.Equal(["a"], Health().Cooling().Keys);
        var sent = models["b"].Requests.Single().Messages[1].Content;
        Assert.Null(Assert.IsType<ToolUseBlock>(Assert.Single(sent)).ProviderData);
    }

    [Fact]
    public async Task Without_a_pool_the_failure_stands()
    {
        var models = new Dictionary<string, FakeModel> { ["a"] = new("a", new ProviderException("down")), ["b"] = new("b") };
        using var client = await Open(new PoolPick(Provider("a"), "k"), null, models, new Observer());

        await Assert.ThrowsAsync<ProviderException>(() => client.SendAsync(new ModelRequest("s", [], [ChatMessage.UserText("t")]), TestContext.Current.CancellationToken));
        Assert.Empty(models["b"].Requests);
    }

    [Fact]
    public async Task A_run_finding_its_provider_busy_moves_to_one_with_a_free_seat()
    {
        var busy = Provider("a", seats: 1);
        using var holder = ProviderSeat.TryTake(Seats, busy, "other");
        var observer = new Observer();

        using var client = await Open(new PoolPick(busy, "k"), Pool([busy, Provider("b")]), Models("a", "b"), observer);

        Assert.Equal("b", client.Provider);
        Assert.Equal(["switch 0 a>b", "seat b -1"], observer.Lines);
        Assert.Empty(Health().Cooling());
    }

    [Fact]
    public async Task A_run_without_somewhere_to_move_waits_for_a_seat_and_says_so_each_minute()
    {
        var busy = Provider("a", seats: 1);
        var holder = ProviderSeat.TryTake(Seats, busy, "other");
        var observer = new Observer();
        var polls = 0;
        Task Delay(TimeSpan pause, CancellationToken _)
        {
            clock.Advance(pause);
            if (++polls == 20)
            {
                holder!.Dispose();
            }

            return Task.CompletedTask;
        }

        using var client = await PooledModelClient.OpenAsync(new PoolPick(busy, "k"), null, (s, _, _) => Task.FromResult<IModelClient>(new FakeModel(s.Name)), Seats, "z",
            observer, clock, Delay, TestContext.Current.CancellationToken);

        Assert.Equal(["wait a", "wait a", "seat a 0"], observer.Lines);
    }

    [Fact]
    public async Task A_seat_given_back_during_the_gates_serves_another_conversation_and_is_taken_again()
    {
        var single = Provider("a", seats: 1);
        var authorSays = new Observer();
        using var author = await Open(new PoolPick(single, "k"), null, Models("a"), authorSays);

        author.ReleaseSeat();
        var reviewerSays = new Observer();
        using (var reviewer = await Open(new PoolPick(single, "k"), null, Models("a"), reviewerSays))
        {
            Assert.Equal(["seat a 0"], reviewerSays.Lines);
        }

        await author.SendAsync(new ModelRequest("s", [], [ChatMessage.UserText("t")]), TestContext.Current.CancellationToken);
        Assert.Equal(["seat a 0", "free a 0", "seat a 0"], authorSays.Lines);
        Assert.Null(ProviderSeat.TryTake(Seats, single, "third"));
    }

    [Fact]
    public async Task A_turn_of_reasoning_only_from_another_model_goes_on_with_a_stand_in_text()
    {
        var models = new Dictionary<string, FakeModel> { ["a"] = new("a", new ProviderException("a: 3 failed requests in a row")), ["b"] = new("b") };
        using var client = await Open(new PoolPick(Provider("a"), "k"), Pool([Provider("a"), Provider("b")]), models, new Observer());
        var request = new ModelRequest("s", [], [ChatMessage.UserText("task"), new ChatMessage(ChatRole.Assistant, [new ThinkingBlock("hm")]), ChatMessage.UserText("go on")]);

        await client.SendAsync(request, TestContext.Current.CancellationToken);

        var sent = Assert.Single(models["b"].Requests.Single().Messages[1].Content);
        Assert.Equal(PooledModelClient.ReasoningOnly, Assert.IsType<TextBlock>(sent).Text);
    }

    [Fact]
    public async Task After_a_switch_and_a_compaction_only_the_other_models_turns_lose_their_reasoning()
    {
        var models = new Dictionary<string, FakeModel> { ["a"] = new("a", new ProviderException("a: 3 failed requests in a row")), ["b"] = new("b") };
        using var client = await Open(new PoolPick(Provider("a"), "k"), Pool([Provider("a"), Provider("b")]), models, new Observer());
        var earlier = new ChatMessage(ChatRole.Assistant, [new ThinkingBlock("a thought before"), new TextBlock("a said")]);
        var byA = new ChatMessage(ChatRole.Assistant, [new ThinkingBlock("a thinks"), new TextBlock("a says")]);
        await client.SendAsync(new ModelRequest("s", [],
            [ChatMessage.UserText("task"), earlier, ChatMessage.UserText("go on"), byA, ChatMessage.UserText("go on")]), TestContext.Current.CancellationToken);

        // Compacted: a new first message, a's last turn moved up, and b's own turn before where the switch was counted.
        var byB = new ChatMessage(ChatRole.Assistant, [new ThinkingBlock("b thinks"), new TextBlock("b says")]);
        await client.SendAsync(new ModelRequest("s", [],
            [ChatMessage.UserText("task and notes"), byA, ChatMessage.UserText("go on"), byB, ChatMessage.UserText("and on")]), TestContext.Current.CancellationToken);

        var sent = models["b"].Requests[^1].Messages;
        Assert.DoesNotContain(sent[1].Content, b => b is ThinkingBlock);
        Assert.Equal("b thinks", Assert.IsType<ThinkingBlock>(sent[3].Content[0]).Text);
    }

    [Fact]
    public async Task Providers_found_busy_at_the_start_are_still_there_for_a_failure_later()
    {
        var a = Provider("a", seats: 1);
        var holder = ProviderSeat.TryTake(Seats, a, "other");
        var models = new Dictionary<string, FakeModel> { ["a"] = new("a"), ["b"] = new("b", new ProviderException("b: 3 failed requests in a row")) };
        var observer = new Observer();
        using var client = await Open(new PoolPick(a, "k"), Pool([a, Provider("b")]), models, observer);
        holder!.Dispose();

        var reply = await client.SendAsync(new ModelRequest("s", [], [ChatMessage.UserText("t")]), TestContext.Current.CancellationToken);

        Assert.Equal("a", ((TextBlock)reply.Content[0]).Text);
        Assert.Equal(["switch 0 a>b", "seat b -1", "switch 1 b>a"], observer.Lines);
    }

    [Fact]
    public async Task A_prompt_over_the_window_neither_moves_the_run_nor_cools_the_provider()
    {
        var overflow = new ProviderException("a: over the context window", ProviderFailure.ContextTooLong) { ContextWindow = 131_072 };
        var models = new Dictionary<string, FakeModel> { ["a"] = new("a", overflow), ["b"] = new("b") };
        var observer = new Observer();
        using var client = await Open(new PoolPick(Provider("a"), "k"), Pool([Provider("a"), Provider("b")]), models, observer);

        var failure = await Assert.ThrowsAsync<ProviderException>(() => client.SendAsync(new ModelRequest("s", [], [ChatMessage.UserText("t")]), TestContext.Current.CancellationToken));

        Assert.Same(overflow, failure);
        Assert.DoesNotContain(observer.Lines, l => l.StartsWith("switch", StringComparison.Ordinal));
        Assert.Empty(models["b"].Requests);
        Assert.Equal("a", client.Provider);
    }

    [Fact]
    public async Task The_last_provider_left_is_waited_out_on_a_passing_failure_and_given_up_on_a_spent_account()
    {
        // Both runs start with somewhere to move (c); c cools down before they fail.
        Health().Cool("b", clock.Now.AddMinutes(30), "earlier");
        var made = 0;
        Task<IModelClient> Create(ProviderSettings s, string _, CancellationToken __) =>
            Task.FromResult<IModelClient>(++made == 1 ? new FakeModel(s.Name, new ProviderException("a: 3 failed requests in a row")) : new FakeModel(s.Name));
        var observer = new Observer();
        using var client = await PooledModelClient.OpenAsync(new PoolPick(Provider("a"), "k"), Pool([Provider("a"), Provider("b"), Provider("c")]), Create, Seats, "z",
            observer, clock, (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken);
        var models = new Dictionary<string, FakeModel> { ["a"] = new("a", new ProviderException("no balance", ProviderFailure.Account)), ["c"] = new("c") };
        using var spent = await Open(new PoolPick(Provider("a"), "k"), Pool([Provider("a"), Provider("c")]), models, new Observer());
        Health().Cool("c", clock.Now.AddMinutes(30), "meanwhile");

        var reply = await client.SendAsync(new ModelRequest("s", [], [ChatMessage.UserText("t")]), TestContext.Current.CancellationToken);

        Assert.Equal("a", ((TextBlock)reply.Content[0]).Text);
        Assert.Equal(2, made);
        Assert.Contains("switch 1 a>a", observer.Lines);
        await Assert.ThrowsAsync<ProviderException>(() => spent.SendAsync(new ModelRequest("s", [], [ChatMessage.UserText("t")]), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task After_a_move_the_run_has_the_window_of_the_provider_it_moved_to()
    {
        var models = new Dictionary<string, FakeModel>
        {
            ["a"] = new("a", new ProviderException("a: 3 failed requests in a row"), window: 1_000_000),
            ["b"] = new("b", window: 131_072),
        };
        using var client = await Open(new PoolPick(Provider("a"), "k"), Pool([Provider("a"), Provider("b")]), models, new Observer());
        Assert.Equal(1_000_000, client.WindowTokens);

        await client.SendAsync(new ModelRequest("s", [], [ChatMessage.UserText("t")]), TestContext.Current.CancellationToken);

        Assert.Equal(131_072, client.WindowTokens);
    }

    [Fact]
    public void A_health_file_of_another_version_is_written_over_whole()
    {
        File.WriteAllBytes(Path.Combine(home, "health.bin"), [1, 2, 3, 4, 5, 6, 7, 8, 9]);

        Health().Cool("a", clock.Now.AddMinutes(5), "502");

        Assert.Equal(["a"], Health().Cooling().Keys);
    }

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(-1L)]
    public void A_damaged_health_file_reads_as_no_cool_downs(long until)
    {
        using (var writer = new BinaryWriter(File.Create(Path.Combine(home, "health.bin"))))
        {
            writer.Write(Vise.Contracts.Host.HostFiles.HealthMagic);
            writer.Write(Vise.Contracts.Host.HostFiles.HealthVersion);
            writer.Write(1);
            writer.Write("a");
            writer.Write(until);
            if (until < 0)
            {
                // A string whose length prefix never ends.
                writer.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
            }
            else
            {
                writer.Write("502");
            }
        }

        Assert.Empty(Health().Cooling());
        Health().Cool("b", clock.Now.AddMinutes(5), "502");
        Assert.Equal(["b"], Health().Cooling().Keys);
    }

    [Fact]
    public async Task Give_up_after_counts_failures_in_a_row()
    {
        var calls = 0;
        var http = new ProviderHttp(new HttpClient(new Handler(() => { calls++; return new HttpResponseMessage(HttpStatusCode.BadGateway); })),
            new RetryPolicy { GiveUpAfter = 2 }, (_, _) => Task.CompletedTask, _ => { });

        var error = await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", () => new(HttpMethod.Post, "https://example.test/"), TestContext.Current.CancellationToken));

        Assert.Equal(2, calls);
        Assert.Equal(ProviderFailure.Transient, error.Failure);
    }

    [Fact]
    public async Task A_refused_key_is_an_account_failure()
    {
        var http = new ProviderHttp(new HttpClient(new Handler(() => new HttpResponseMessage(HttpStatusCode.Unauthorized))),
            new RetryPolicy(), (_, _) => Task.CompletedTask, _ => { });

        var error = await Assert.ThrowsAsync<ProviderException>(() => http.PostAsync("p", () => new(HttpMethod.Post, "https://example.test/"), TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailure.Account, error.Failure);
    }

    private sealed class Handler(Func<HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply());
    }

    private static Dictionary<string, FakeModel> Models(params string[] names) => names.ToDictionary(n => n, n => new FakeModel(n));

    private Task<PooledModelClient> Open(PoolPick first, ProviderPool? pool, Dictionary<string, FakeModel> models, Observer observer) =>
        PooledModelClient.OpenAsync(first, pool, (s, _, _) => Task.FromResult<IModelClient>(models[s.Name]), Seats, "z", observer, clock, (_, _) => Task.CompletedTask,
            TestContext.Current.CancellationToken);
}
