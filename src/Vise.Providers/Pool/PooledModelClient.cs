using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Pool;

/// <summary>What the pool did, for the run's journal.</summary>
public interface IPoolObserver
{
    void SeatTaken(string provider, int seat, TimeSpan waited);

    void SeatWaiting(string provider, int seats, TimeSpan waited);

    void Switched(int atStep, string from, string target, string model, string reason);
}

/// <summary>
/// The model of a run, held on a seat of its provider. When the provider fails (after <c>switchAfter</c> failed requests,
/// at once on an account limit) and the pool has another one with a free seat, the same conversation goes on there; the
/// failed provider cools down. With no pool, or none left, the failure stands.
/// </summary>
public sealed class PooledModelClient : IModelClient, IDisposable
{
    private static readonly TimeSpan SeatPoll = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SeatNotice = TimeSpan.FromMinutes(1);

    private readonly ProviderPool? pool;
    private readonly Func<ProviderSettings, string, CancellationToken, Task<IModelClient>> create;
    private readonly string seatsDir;
    private readonly string run;
    private readonly IPoolObserver observer;
    private readonly TimeProvider time;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private IModelClient current = null!;
    private ProviderSeat seat = null!;
    private int steps;

    // Messages before this index came from another provider: their thinking and signatures are not sent on.
    private int foreignBefore;

    private PooledModelClient(
        ProviderPool? pool, Func<ProviderSettings, string, CancellationToken, Task<IModelClient>> create, string seatsDir, string run, IPoolObserver observer,
        TimeProvider time, Func<TimeSpan, CancellationToken, Task> delay)
    {
        this.pool = pool;
        this.create = create;
        this.seatsDir = seatsDir;
        this.run = run;
        this.observer = observer;
        this.time = time;
        this.delay = delay;
    }

    public string Provider => current.Provider;

    public string Model => current.Model;

    /// <summary>Takes a seat at <paramref name="first"/>; when all are taken, moves to a pool provider with a free one, else waits.</summary>
    /// <param name="pool">Null for a run that stays on its provider (a reviewer).</param>
    public static async Task<PooledModelClient> OpenAsync(
        PoolPick first, ProviderPool? pool, Func<ProviderSettings, string, CancellationToken, Task<IModelClient>> create, string seatsDir, string run,
        IPoolObserver observer, TimeProvider time, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken cancellationToken)
    {
        var client = new PooledModelClient(pool, create, seatsDir, run, observer, time, delay);
        var started = time.GetTimestamp();
        var pick = first;
        var taken = ProviderSeat.TryTake(seatsDir, pick.Settings, run);
        while (taken is null && pool is not null && pool.CanSwitch(pick.Settings.Name)
               && pool.NextAfter(pick.Settings.Name, null, "busy") is { } other)
        {
            observer.Switched(0, pick.Settings.Name, other.Settings.Name, other.Settings.Model,
                $"busy: all {pick.Settings.MaxConcurrent} seat(s) of {pick.Settings.Name} taken by other runs");
            pick = other;
            taken = ProviderSeat.TryTake(seatsDir, pick.Settings, run);
        }

        // Every provider the pool could give is busy too: wait for the first one.
        if (taken is null && pick != first)
        {
            observer.Switched(0, pick.Settings.Name, first.Settings.Name, first.Settings.Model, "no provider with a free seat: waiting for the first one");
            pick = first;
        }

        TimeSpan? noticed = null;
        while (taken is null)
        {
            var waited = time.GetElapsedTime(started);
            if (noticed is null || waited - noticed >= SeatNotice)
            {
                observer.SeatWaiting(pick.Settings.Name, pick.Settings.MaxConcurrent, waited);
                noticed = waited;
            }

            await delay(SeatPoll, cancellationToken);
            taken = ProviderSeat.TryTake(seatsDir, pick.Settings, run);
        }

        client.seat = taken;
        client.current = await create(pick.Settings, pick.Key, cancellationToken);
        observer.SeatTaken(pick.Settings.Name, taken.Index, time.GetElapsedTime(started));
        return client;
    }

    public async Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        steps++;
        while (true)
        {
            try
            {
                return await current.SendAsync(Clean(request), cancellationToken);
            }
            catch (ProviderException e) when (pool is not null && pool.CanSwitch(current.Provider) && Next(e) is { } next)
            {
                observer.Switched(steps, current.Provider, next.Pick.Settings.Name, next.Pick.Settings.Model, e.Message);
                seat.Dispose();
                seat = next.Seat;
                current = await create(next.Pick.Settings, next.Pick.Key, cancellationToken);
                foreignBefore = request.Messages.Count;
            }
        }
    }

    public void Dispose() => seat?.Dispose();

    // The next provider with a free seat: the failed one cools down, busy ones are only skipped.
    private (PoolPick Pick, ProviderSeat Seat)? Next(ProviderException failure)
    {
        var pick = pool!.NextAfter(current.Provider, failure.Failure, failure.Message);
        while (pick is not null)
        {
            if (ProviderSeat.TryTake(seatsDir, pick.Settings, run) is { } free)
            {
                return (pick, free);
            }

            pick = pool.NextAfter(pick.Settings.Name, null, "busy");
        }

        return null;
    }

    private ModelRequest Clean(ModelRequest request)
    {
        if (foreignBefore == 0)
        {
            return request;
        }

        var messages = new List<ChatMessage>(request.Messages.Count);
        for (var i = 0; i < request.Messages.Count; i++)
        {
            var message = request.Messages[i];
            messages.Add(i >= foreignBefore || message.Role != ChatRole.Assistant ? message : message with
            {
                Content = [.. message.Content.Where(b => b is not ThinkingBlock).Select(b => b is ToolUseBlock t ? t with { ProviderData = null } : b)],
            });
        }

        return request with { Messages = messages };
    }
}
