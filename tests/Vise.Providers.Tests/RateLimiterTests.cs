using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Pool;

namespace Vise.Providers.Tests;

public sealed class RateLimiterTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("vise-rate-").FullName;
    private readonly Clock clock = new();
    private readonly List<TimeSpan> waits = [];

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 6, 23, 59, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private RateLimiter Limiter(int rpm = 0, long tpm = 0, int rpd = 0) => new(
        Path.Combine(dir, "p.bin"),
        new ProviderSettings { Name = "p", Api = ProviderApi.OpenAi, Url = "u", Model = "m", Rpm = rpm, Tpm = tpm, Rpd = rpd },
        clock,
        (pause, _) => { waits.Add(pause); clock.Now += pause; return Task.CompletedTask; },
        _ => { });

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_full_minute_of_requests_waits_for_the_oldest_to_leave()
    {
        var limiter = Limiter(rpm: 2);
        await limiter.ReserveAsync(10, Token);
        clock.Now += TimeSpan.FromSeconds(20);
        await limiter.ReserveAsync(10, Token);

        await limiter.ReserveAsync(10, Token);

        Assert.Equal(40.2, Assert.Single(waits).TotalSeconds, 3);
    }

    [Fact]
    public async Task Tokens_over_the_minute_wait_until_enough_leave_and_the_real_count_replaces_the_estimate()
    {
        var limiter = Limiter(tpm: 1000);
        var first = await limiter.ReserveAsync(100, Token);
        limiter.Settle(first, 700);
        clock.Now += TimeSpan.FromSeconds(30);

        await limiter.ReserveAsync(400, Token);

        Assert.Equal(30.2, Assert.Single(waits).TotalSeconds, 3);
    }

    [Fact]
    public async Task One_request_over_the_whole_token_limit_is_sent_without_waiting()
    {
        var limiter = Limiter(tpm: 1000);
        await limiter.ReserveAsync(500, Token);

        await limiter.ReserveAsync(5000, Token);

        Assert.Empty(waits);
    }

    [Fact]
    public async Task A_spent_day_gives_the_provider_up_until_the_next_utc_day()
    {
        var limiter = Limiter(rpd: 1);
        await limiter.ReserveAsync(1, Token);

        var error = await Assert.ThrowsAsync<ProviderException>(() => limiter.ReserveAsync(1, Token));
        Assert.Equal(ProviderFailure.DayLimit, error.Failure);

        clock.Now += TimeSpan.FromMinutes(1);
        await limiter.ReserveAsync(1, Token);
    }

    [Fact]
    public async Task A_wait_longer_than_the_most_gives_the_provider_up()
    {
        var limiter = Limiter(rpm: 1);
        await limiter.ReserveAsync(1, Token);
        clock.Now -= TimeSpan.FromSeconds(60);

        var error = await Assert.ThrowsAsync<ProviderException>(() => limiter.ReserveAsync(1, Token));

        Assert.Equal(ProviderFailure.Transient, error.Failure);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task Runs_share_the_ledger()
    {
        await Limiter(rpm: 1).ReserveAsync(1, Token);

        await Limiter(rpm: 1).ReserveAsync(1, Token);

        Assert.Equal(60.2, Assert.Single(waits).TotalSeconds, 3);
    }

    [Fact]
    public async Task A_provider_without_limits_keeps_no_ledger()
    {
        Assert.Equal(0, await Limiter().ReserveAsync(1, Token));
        Assert.False(File.Exists(Path.Combine(dir, "p.bin")));
    }
}
