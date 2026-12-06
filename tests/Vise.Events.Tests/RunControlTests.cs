using Vise.Abstractions.Events;
using Vise.Contracts.Events;
using Vise.Events.Runs;

namespace Vise.Events.Tests;

public sealed class RunControlTests : IDisposable
{
    private static readonly SilenceLimits Limits = new(TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(65));

    private readonly string dir = Directory.CreateTempSubdirectory("vise-runs-").FullName;
    private readonly Clock clock = new();
    private readonly List<string> exits = [];

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private sealed class Clock : TimeProvider
    {
        private long ticks;

        public override long GetTimestamp() => ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero).AddTicks(ticks);

        public void Advance(TimeSpan by) => ticks += by.Ticks;
    }

    private sealed class NullSink : IEventSink
    {
        public void Write(RunEvent runEvent)
        {
        }
    }

    private RunRegistry Registry => new(Path.Combine(dir, "runs"));

    private RunControl Control(RunEntry entry) => new(entry, Limits, clock, exits.Add, watch: false, TestContext.Current.CancellationToken);

    private DateTimeOffset Now => clock.GetUtcNow();

    [Fact]
    public void A_live_run_is_listed_with_its_journals_and_gone_when_it_ends()
    {
        var registry = Registry;
        var entry = registry.Register("task", "/work", Now);
        entry.AddJournal(Path.Combine(dir, "a.jsonl"));

        var run = Assert.Single(registry.Live());
        Assert.Equal(("task", "/work", Environment.ProcessId), (run.Zone, run.Workspace, run.ProcessId));
        Assert.Equal([Path.Combine(dir, "a.jsonl")], run.Journals);
        Assert.True(registry.Alive(entry.Id));

        entry.Dispose();
        Assert.Empty(registry.Live());
        Assert.False(registry.Alive(entry.Id));
    }

    [Fact]
    public void A_stop_asked_for_ends_the_run_as_stopped()
    {
        var registry = Registry;
        using var control = Control(registry.Register("task", "/work", Now));

        registry.RequestStop(control.Id);
        control.Look();

        Assert.Equal(RunControl.Stopped, control.EndStatus);
        Assert.True(control.Token.IsCancellationRequested);
    }

    [Fact]
    public void A_silence_longer_than_a_model_step_stalls_the_run()
    {
        using var control = Control(Registry.Register("task", "/work", Now));
        control.Seen(new ModelResponded(Now, 1, 0, 0, 0, 0, 0, null, null, null, 0));

        clock.Advance(TimeSpan.FromMinutes(19));
        control.Look();
        Assert.Null(control.EndStatus);

        clock.Advance(TimeSpan.FromMinutes(2));
        control.Look();
        Assert.Equal(RunControl.Stalled, control.EndStatus);
        Assert.Contains("the model", control.EndReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_test_run_may_stay_silent_as_long_as_the_tests_may_take()
    {
        using var control = Control(Registry.Register("task", "/work", Now));
        control.Seen(new ToolCalled(Now, 3, "run_tests", "{}"));

        clock.Advance(TimeSpan.FromMinutes(60));
        control.Look();
        Assert.Null(control.EndStatus);

        clock.Advance(TimeSpan.FromMinutes(6));
        control.Look();
        Assert.Equal(RunControl.Stalled, control.EndStatus);
        Assert.Contains("run_tests", control.EndReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Notes_and_gate_verdicts_keep_the_tests_limit_of_the_start_and_of_the_gates()
    {
        using var control = Control(Registry.Register("task", "/work", Now));
        control.Seen(new RunNote(Now, "the base check runs the named tests"));
        clock.Advance(TimeSpan.FromMinutes(40));
        control.Look();
        Assert.Null(control.EndStatus);

        control.Seen(new FinalAnswer(Now, "STATUS: done"));
        control.Seen(new GateChecked(Now, "test-changes", true, ""));
        control.Seen(new SeatTaken(Now, "p", 1, 0));
        clock.Advance(TimeSpan.FromMinutes(40));
        control.Look();
        Assert.Null(control.EndStatus);

        control.Seen(new ToolReturned(Now, 4, "read", false, 10));
        clock.Advance(TimeSpan.FromMinutes(21));
        control.Look();
        Assert.Equal(RunControl.Stalled, control.EndStatus);
    }

    [Fact]
    public void Another_tool_gets_the_step_limit()
    {
        using var control = Control(Registry.Register("task", "/work", Now));
        control.Seen(new ToolCalled(Now, 3, "grep", "{}"));

        clock.Advance(TimeSpan.FromMinutes(21));
        control.Look();

        Assert.Equal(RunControl.Stalled, control.EndStatus);
        Assert.Contains("the tool grep", control.EndReason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_that_does_not_wind_down_within_the_grace_ends_the_process_and_its_journals()
    {
        var registry = Registry;
        var journal = Path.Combine(dir, "run.jsonl");
        using var sink = new JsonlEventSink(journal);
        using var control = Control(registry.Register("task", "/work", Now));
        // The run's writer still holds the journal, as a run that does not wind down does.
        control.Watch(sink, journal).Write(new ModelResponded(Now, 1, 0, 0, 0, 0, 0, null, null, null, 0));

        registry.RequestStop(control.Id);
        control.Look();
        clock.Advance(TimeSpan.FromSeconds(30));
        control.Look();
        Assert.Empty(exits);

        clock.Advance(TimeSpan.FromSeconds(31));
        control.Look();
        Assert.Equal([RunControl.Stopped], exits);
        Assert.Equal("runner_end", Journals.Tail(journal, 1)[0]["type"]!.ToString());
        Assert.Equal("stopped", Journals.Tail(journal, 1)[0]["status"]!.ToString());
    }

    [Fact]
    public void A_journal_is_ended_once()
    {
        var journal = Path.Combine(dir, "j.jsonl");
        File.WriteAllText(journal, "{\"type\":\"response\"}\n");

        Assert.True(Journals.MarkEnded(journal, "stopped", Now));
        Assert.False(Journals.MarkEnded(journal, "stalled", Now));
        Assert.Equal(2, File.ReadAllLines(journal).Length);
    }

    [Fact]
    public void Events_written_through_the_control_reach_the_journal()
    {
        using var control = Control(Registry.Register("task", "/work", Now));
        var sink = control.Watch(new NullSink(), Path.Combine(dir, "x.jsonl"));
        sink.Write(new ToolCalled(Now, 1, "run_tests", "{}"));
        clock.Advance(TimeSpan.FromMinutes(30));

        control.Look();

        Assert.Null(control.EndStatus);
    }
}
