using Vise.Abstractions.Events;
using Vise.Contracts.Events;

namespace Vise.Events.Runs;

/// <summary>How long a run may stay silent: through a model request or tool, and through a test run.</summary>
/// <param name="Step">A model request or a tool call; the model's own time limit and some margin.</param>
/// <param name="Tests">A build and test run (<c>run_tests</c>, the gates after a report of done, the base check before the first step).</param>
public sealed record SilenceLimits(TimeSpan Step, TimeSpan Tests);

/// <summary>
/// The life of one command's run: registered for <c>vise stop</c> and <c>vise watch</c>, stopped when asked, and stalled
/// when its journals stay silent longer than what it waits for may take. Either cancels <see cref="Token"/>; when the run
/// does not wind down within the grace, the process ends. On dispose, journals left without an end get one.
/// </summary>
public sealed class RunControl : IDisposable
{
    public const string Stopped = "stopped";
    public const string Stalled = "stalled";

    private static readonly TimeSpan Check = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    private readonly RunEntry entry;
    private readonly SilenceLimits limits;
    private readonly TimeProvider time;
    private readonly Action<string> exit;
    private readonly CancellationTokenSource cancel;
    private readonly CancellationTokenSource watching = new();
    private readonly Task watcher;
    private readonly Lock gate = new();
    private long lastEvent;
    private TimeSpan limit;
    private string waitingFor = "the start";
    private long? endedAt;

    /// <param name="exit">Ends the process when a stopped run does not wind down; gets the status.</param>
    public RunControl(RunEntry entry, SilenceLimits limits, TimeProvider time, Action<string> exit, bool watch, CancellationToken outer)
    {
        this.entry = entry;
        this.limits = limits;
        this.time = time;
        this.exit = exit;
        cancel = CancellationTokenSource.CreateLinkedTokenSource(outer);
        lastEvent = time.GetTimestamp();
        limit = limits.Tests;
        watcher = watch ? Task.Run(WatchAsync, CancellationToken.None) : Task.CompletedTask;
    }

    public CancellationToken Token => cancel.Token;

    /// <summary><see cref="Stopped"/> or <see cref="Stalled"/> once the run is ended from outside; null while it runs its course.</summary>
    public string? EndStatus { get; private set; }

    public string? EndReason { get; private set; }

    public string Id => entry.Id;

    /// <summary>The journals of the run: its own and its reviewers'.</summary>
    public IReadOnlyList<string> JournalFiles => entry.Record.Journals;

    /// <summary>A sink that tells this control of every event it writes.</summary>
    public IEventSink Watch(IEventSink inner, string journal)
    {
        entry.AddJournal(journal);
        return new WatchedSink(inner, this);
    }

    /// <summary>
    /// An event of the run: it is alive. Events that begin a phase say what it waits for next; the rest (notes, seats,
    /// gate verdicts, the base check's lines) leave the wait as it was, so tests before the first step or between gates
    /// keep the tests' limit.
    /// </summary>
    public void Seen(RunEvent e)
    {
        lock (gate)
        {
            lastEvent = time.GetTimestamp();
            (limit, waitingFor) = e switch
            {
                ToolCalled { Tool: "run_tests" } => (limits.Tests, "run_tests"),
                FinalAnswer => (limits.Tests, "the gates after the report"),
                ToolCalled call => (limits.Step, $"the tool {call.Tool}"),
                ModelResponded or ToolReturned => (limits.Step, "the model"),
                _ => (limit, waitingFor),
            };
        }
    }

    /// <summary>One look: a stop asked for, a silence too long, a stopped run that did not wind down.</summary>
    public void Look()
    {
        bool cancelNow = false, exitNow = false;
        lock (gate)
        {
            if (endedAt is { } ended)
            {
                exitNow = time.GetElapsedTime(ended) > Grace;
            }
            else if (entry.StopRequested)
            {
                cancelNow = End(Stopped, "stopped by vise stop");
            }
            else if (time.GetElapsedTime(lastEvent) is var silent && silent > limit)
            {
                cancelNow = End(Stalled, $"no event for {silent.TotalMinutes:0} min while waiting for {waitingFor} (limit {limit.TotalMinutes:0} min)");
            }
        }

        // Outside the lock: cancellation callbacks may write events.
        if (cancelNow)
        {
            cancel.Cancel();
        }

        if (exitNow)
        {
            MarkJournals();
            exit(EndStatus!);
        }
    }

    public void Dispose()
    {
        watching.Cancel();
        try
        {
            watcher.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Cancelled.
        }

        if (EndStatus is not null)
        {
            MarkJournals();
        }

        entry.Dispose();
        cancel.Dispose();
        watching.Dispose();
    }

    private bool End(string status, string reason)
    {
        EndStatus = status;
        EndReason = reason;
        endedAt = time.GetTimestamp();
        return true;
    }

    private void MarkJournals()
    {
        foreach (var journal in entry.Record.Journals)
        {
            Journals.MarkEnded(journal, EndStatus!, time.GetUtcNow());
        }
    }

    private async Task WatchAsync()
    {
        while (!watching.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Check, time, watching.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            Look();
        }
    }

    private sealed class WatchedSink(IEventSink inner, RunControl control) : IEventSink
    {
        public void Write(RunEvent runEvent)
        {
            inner.Write(runEvent);
            control.Seen(runEvent);
        }
    }
}
