using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Pool;

/// <summary>What the pool did, for the run's journal.</summary>
public interface IPoolObserver
{
    void SeatTaken(string provider, int seat, TimeSpan waited);

    void SeatWaiting(string provider, int seats, TimeSpan waited);

    void SeatReleased(string provider, int seat);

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
    private IModelClient? current;
    private PoolPick currentPick = null!;
    private ProviderSeat? seat;
    private int steps;

    // The current client gives a failing provider up after switchAfter failures (there was somewhere to move when it was made).
    private bool givesUp;

    // The model's turns another provider wrote: their thinking and signatures are not sent on. Kept by the message itself,
    // not its place, so a turn is still known after the conversation is compacted around it.
    private readonly HashSet<ChatMessage> foreign = new(ReferenceEqualityComparer.Instance);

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

    public string Provider => current!.Provider;

    public string Model => current!.Model;

    // The provider in use now: after a move to one with a smaller window, the run's limit follows it.
    public long WindowTokens => current?.WindowTokens ?? 0;

    public long MaxOutputTokens => current?.MaxOutputTokens ?? 0;

    /// <summary>Takes a seat at <paramref name="first"/>; when all are taken, moves to a pool provider with a free one, else waits.</summary>
    /// <param name="pool">Null for a run that stays on its provider (a reviewer).</param>
    public static async Task<PooledModelClient> OpenAsync(
        PoolPick first, ProviderPool? pool, Func<ProviderSettings, string, CancellationToken, Task<IModelClient>> create, string seatsDir, string run,
        IPoolObserver observer, TimeProvider time, Func<TimeSpan, CancellationToken, Task> delay, CancellationToken cancellationToken)
    {
        var client = new PooledModelClient(pool, create, seatsDir, run, observer, time, delay);
        await client.TakeSeatAsync(first, [], cancellationToken);
        return client;
    }

    /// <summary>
    /// Gives the seat back while the run does not talk to the model (its gates: a full run, a review on another
    /// conversation). The next request takes one again. A run that waits for a seat then never holds one, so two runs
    /// whose reviewers wait for each other's seats cannot lock up.
    /// </summary>
    public void ReleaseSeat()
    {
        if (seat is { } held)
        {
            held.Dispose();
            observer.SeatReleased(held.Provider, held.Index);
        }

        seat = null;
    }

    public async Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        steps++;
        if (seat is null)
        {
            await TakeSeatAsync(currentPick, request.Messages, cancellationToken);
        }

        while (true)
        {
            try
            {
                return await current!.SendAsync(Clean(request), cancellationToken);
            }
            // A prompt over the window is no fault of the provider: moving or cooling it down cures nothing.
            catch (ProviderException e) when (pool is not null && givesUp && e.Failure != ProviderFailure.ContextTooLong)
            {
                if (Next(e) is { } next)
                {
                    observer.Switched(steps, current!.Provider, next.Pick.Settings.Name, next.Pick.Settings.Model, e.Message);
                    seat?.Dispose();
                    seat = next.Seat;
                    await UseAsync(next.Pick, request.Messages, cancellationToken);
                    continue;
                }

                // The others went busy, cool or given up since: a passing failure is waited out here, a spent account is not.
                if (e.Failure != ProviderFailure.Transient)
                {
                    throw;
                }

                observer.Switched(steps, current!.Provider, currentPick.Settings.Name, currentPick.Settings.Model,
                    $"nowhere to move after '{e.Message}': staying, its failures waited out");
                current = await create(currentPick.Settings, currentPick.Key, cancellationToken);
                givesUp = false;
            }
        }
    }

    public void Dispose() => seat?.Dispose();

    // A seat at the wanted provider, or at a pool provider with a free one; with none free, the wait is for the wanted one.
    private async Task TakeSeatAsync(PoolPick wanted, IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        var pick = wanted;
        var passed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taken = ProviderSeat.TryTake(seatsDir, pick.Settings, run);
        while (taken is null && pool is not null && pool.NextAfter(pick.Settings.Name, null, "busy", passed) is { } other)
        {
            observer.Switched(steps, pick.Settings.Name, other.Settings.Name, other.Settings.Model,
                $"busy: all {pick.Settings.MaxConcurrent} seat(s) of {pick.Settings.Name} taken by other runs");
            pick = other;
            taken = ProviderSeat.TryTake(seatsDir, pick.Settings, run);
        }

        if (taken is null && pick != wanted)
        {
            observer.Switched(steps, pick.Settings.Name, wanted.Settings.Name, wanted.Settings.Model, "no provider with a free seat: waiting for the first one");
            pick = wanted;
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

        seat = taken;
        await UseAsync(pick, messages, cancellationToken);
        observer.SeatTaken(pick.Settings.Name, taken.Index, time.GetElapsedTime(started));
    }

    private async Task UseAsync(PoolPick pick, IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
    {
        if (current is not null && current.Provider == pick.Settings.Name)
        {
            return;
        }

        if (current is not null)
        {
            foreach (var message in messages)
            {
                if (message.Role == ChatRole.Assistant)
                {
                    foreign.Add(message);
                }
            }
        }

        current = await create(pick.Settings, pick.Key, cancellationToken);
        currentPick = pick;
        givesUp = pool?.CanSwitch(pick.Settings.Name) == true;
    }

    // The next provider with a free seat: the failed one cools down, busy ones are only skipped.
    private (PoolPick Pick, ProviderSeat Seat)? Next(ProviderException failure)
    {
        var passed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pick = pool!.NextAfter(current!.Provider, failure.Failure, failure.Message, passed);
        while (pick is not null)
        {
            if (ProviderSeat.TryTake(seatsDir, pick.Settings, run) is { } free)
            {
                return (pick, free);
            }

            pick = pool.NextAfter(pick.Settings.Name, null, "busy", passed);
        }

        return null;
    }

    internal const string ReasoningOnly = "(a step of reasoning by another model, not carried over)";

    private ModelRequest Clean(ModelRequest request)
    {
        if (foreign.Count == 0)
        {
            return request;
        }

        var messages = new List<ChatMessage>(request.Messages.Count);
        foreach (var message in request.Messages)
        {
            if (!foreign.Contains(message))
            {
                messages.Add(message);
                continue;
            }

            List<ContentBlock> kept = [.. message.Content.Where(b => b is not ThinkingBlock).Select(b => b is ToolUseBlock t ? t with { ProviderData = null } : b)];
            // A turn that was only reasoning would go out empty, which the APIs refuse.
            messages.Add(message with { Content = kept.Count > 0 ? kept : [new TextBlock(ReasoningOnly)] });
        }

        return request with { Messages = messages };
    }
}
