using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Providers;
using Vise.Contracts.Events;
using Vise.Core.Agent;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Events;
using Vise.Events;
using Vise.Events.Runs;
using Vise.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pool;
using Vise.Testing;
using Vise.Tools.Files;
using Vise.Tools.Registry;

namespace Vise.Cli.Running;

/// <summary>One agent run of any mode: provider (and its pool), journal, loop, report and the summary lines.</summary>
internal sealed class AgentRunner : IDisposable, IPoolObserver
{
    /// <summary>The provider name that lets the pool pick one.</summary>
    public const string AutoProvider = "auto";

    public static readonly TimeSpan ModelTimeout = TimeSpan.FromMinutes(15);

    private readonly TimeProvider time = TimeProvider.System;
    private readonly string sessionDir;
    private readonly string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    private readonly JsonlEventSink journal;
    private readonly ConversationLog transcript;
    private readonly IEventSink events;
    private readonly HttpClient http = new() { Timeout = ModelTimeout };
    private readonly UserPaths userPaths = UserPaths.FromEnvironment();
    private readonly ProviderPool pool;
    private readonly bool pooled;
    private readonly PoolPick? named;
    private readonly long started;
    private PooledModelClient? model;
    private Compactor? compactor;

    /// <param name="pooled">The run may move to another provider of the pool when its own fails (an implementer, not a reviewer).</param>
    /// <param name="control">The command's run, told of every event: for vise stop, vise watch and the silence watch.</param>
    public AgentRunner(string providerName, string sessionDir, bool pooled = true, RunControl? control = null)
    {
        var catalog = ProviderCatalog.Load(userPaths.ProvidersFile);
        var keys = new ApiKeyResolver(userPaths, Environment.GetEnvironmentVariable);
        pool = new ProviderPool(catalog, p => TryKey(keys, p), new ProviderHealth(Path.Combine(userPaths.Home, "health.bin"), time), time, Random.Shared);
        this.pooled = pooled;
        if (!providerName.Equals(AutoProvider, StringComparison.OrdinalIgnoreCase))
        {
            var settings = catalog.Get(providerName);
            named = new PoolPick(settings, keys.Resolve(settings));
        }

        this.sessionDir = sessionDir;
        var path = Path.Combine(sessionDir, $"{stamp}.jsonl");
        journal = new JsonlEventSink(path);
        transcript = new ConversationLog(Path.Combine(sessionDir, stamp + Contracts.Host.SessionFiles.TranscriptSuffix));
        events = control?.Watch(journal, path) ?? journal;
        started = time.GetTimestamp();
    }

    private AgentLoop? loop;

    /// <summary>How far the last run got, also when it ended by an exception (a stop, a provider failure).</summary>
    public LoopProgress Progress => loop?.Progress ?? LoopProgress.None;

    /// <param name="conversation">Where the conversation is kept as it grows, for a later run to go on with it.</param>
    /// <param name="history">The earlier conversation the task continues.</param>
    public Task<AgentResult> RunAsync(
        string zone, string mode, string system, string task, IEnumerable<ITool> tools, ToolAccess access, CancellationToken cancellationToken,
        IReadOnlyList<Abstractions.Agent.IDoneGate>? gates = null, ConversationLog? conversation = null,
        IReadOnlyList<Abstractions.Conversation.ChatMessage>? history = null, TrimSettings? trim = null, BatchNudge? nudge = null,
        IReadOnlyList<ShownLines>? shown = null, ReportCheck? reported = null, CompactionSettings? compact = null, Func<string?>? state = null) =>
        RunAsync(zone, mode, system, task, new ToolRegistry(tools, access), cancellationToken, gates, conversation: conversation, history: history, trim: trim,
            nudge: nudge, shown: shown, reported: reported, compact: compact, state: state);

    /// <param name="gateEveryAnswer">Every final answer goes through the gates, not only a report of done (a reviewer's reply).</param>
    /// <param name="reported">The answer the mode asks for, and the nudge for a reply that is not it; null takes any answer.</param>
    /// <param name="compact">Compaction near the window; null leaves the window to the trimmer.</param>
    /// <param name="state">What the harness knows of the work for a compaction's state block, besides the calls.</param>
    public async Task<AgentResult> RunAsync(
        string zone, string mode, string system, string task, IToolSet tools, CancellationToken cancellationToken,
        IReadOnlyList<Abstractions.Agent.IDoneGate>? gates = null, bool gateEveryAnswer = false, ConversationLog? conversation = null,
        IReadOnlyList<Abstractions.Conversation.ChatMessage>? history = null, TrimSettings? trim = null, BatchNudge? nudge = null,
        IReadOnlyList<ShownLines>? shown = null, ReportCheck? reported = null, CompactionSettings? compact = null, Func<string?>? state = null)
    {
        try
        {
            model ??= await OpenAsync(zone, mode, cancellationToken);
            var seatFree = gates?.Select(IDoneGate (g) => new SeatFreeGate(g, model)).ToList();
            var opened = model;
            var trimmer = trim is null ? null : new ContextTrimmer(trim, name => tools.Find(name)?.Access == ToolAccess.Read, () => opened.WindowTokens);
            if (trimmer?.WindowProblem(opened.Provider) is { } problem)
            {
                throw new ConfigException(problem);
            }

            compactor = compact is null ? null : new Compactor(compact, name => Kind(tools, name), state);
            if (compactor is not null && history is { Count: > 0 })
            {
                // Earlier runs' calls and tasks, also those their compactions dropped: the state block lists the whole work,
                // and a compacted conversation opens with every task, not only the first.
                compactor.Seen(conversation?.Exists == true ? conversation.LoadAll() : history);
                foreach (var earlier in conversation?.LoadTasks() ?? [])
                {
                    compactor.Tasked(earlier);
                }
            }

            conversation?.AppendTask(task);

            loop = new AgentLoop(model, tools, events, time, seatFree, gateEveryAnswer, trimmer, nudge, reported, compactor);
            return await loop.RunAsync(system, task, cancellationToken, history, message =>
                {
                    conversation?.Append(message);
                    transcript.Append(message);
                }, shown, compacted =>
                {
                    conversation?.AppendCompaction(compacted);
                    transcript.AppendCompaction(compacted);
                });
        }
        catch (ProviderException e)
        {
            return new AgentResult(AgentStatus.Failed, e.Message, Progress.Steps, Progress.Usage, Progress.CostUsd);
        }
    }

    private async Task<PooledModelClient> OpenAsync(string zone, string mode, CancellationToken cancellationToken)
    {
        var first = named ?? pool.Pick() ?? throw new ConfigException("no usable provider in the pool: every one is disabled, review-only, without a key or cooling down");
        events.Write(new SessionStarted(time.GetUtcNow(), RunEvent.SchemaVersion, zone, mode, first.Settings.Name, first.Settings.Model));
        return await PooledModelClient.OpenAsync(first, pooled ? pool : null, CreateAsync, Path.Combine(userPaths.Home, "seats"),
            $"{zone} {sessionDir}", this, time, Task.Delay, cancellationToken);
    }

    // With somewhere to move, a failing provider is given up after switchAfter failures in a row instead of waited out.
    private async Task<IModelClient> CreateAsync(ProviderSettings settings, string key, CancellationToken cancellationToken)
    {
        var ordered = await new OpenRouterOrder(http, Path.Combine(userPaths.Home, "cache"), time, Note).ApplyAsync(settings, cancellationToken, key);
        return new ModelClientFactory(http, new RetryPolicy { GiveUpAfter = pooled && pool.CanSwitch(settings.Name) ? pool.Settings.SwitchAfter : 0 }, Warn,
            Path.Combine(userPaths.Home, "rate"), time, pool.Settings, Note, ProviderHeaders.SessionId(sessionDir)).Create(ordered, key);
    }

    private void Note(string text) => events.Write(new RunNote(time.GetUtcNow(), text));

    // What a call is to a compaction's state block: reads with their ranges, test runs with their verdicts, and every
    // other call that may write as a change.
    private static CallKind Kind(IToolSet tools, string name) => name switch
    {
        ReadTool.Name => CallKind.Read,
        RunTestsTool.Name => CallKind.Test,
        _ => tools.Find(name)?.Access == ToolAccess.Write ? CallKind.Change : CallKind.Other,
    };

    private static string? TryKey(ApiKeyResolver keys, ProviderSettings provider)
    {
        try
        {
            return keys.Resolve(provider);
        }
        catch (ConfigException)
        {
            return null;
        }
    }

    // The run gives its seat back while a gate works (a full run, a review): it does not talk to the model meanwhile.
    private sealed class SeatFreeGate(IDoneGate inner, PooledModelClient model) : IDoneGate
    {
        public string Name => inner.Name;

        public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
        {
            model.ReleaseSeat();
            return inner.CheckAsync(report, cancellationToken);
        }
    }

    void IPoolObserver.SeatTaken(string provider, int seat, TimeSpan waited) =>
        events.Write(new SeatTaken(time.GetUtcNow(), provider, seat, (long)waited.TotalMilliseconds));

    void IPoolObserver.SeatReleased(string provider, int seat) => events.Write(new SeatReleased(time.GetUtcNow(), provider, seat));

    void IPoolObserver.SeatWaiting(string provider, int seats, TimeSpan waited)
    {
        events.Write(new SeatWaiting(time.GetUtcNow(), provider, seats, (long)waited.TotalMilliseconds));
        Console.Error.WriteLine($"SEAT WAIT: all {seats} seat(s) of {provider} are taken; waited {waited.TotalSeconds:0} s");
    }

    void IPoolObserver.Switched(int atStep, string from, string target, string model, string reason)
    {
        events.Write(new ProviderSwitched(time.GetUtcNow(), atStep, from, target, model, reason));
        Console.Error.WriteLine($"PROVIDER SWITCH: {from} -> {target} ({reason})");
    }

    public void Record(RunEvent e) => events.Write(e);

    public void Warn(string text)
    {
        events.Write(new RunWarning(time.GetUtcNow(), text));
        Console.Error.WriteLine(text);
    }

    /// <summary>Ends the journal and writes the report, printing nothing: a run inside another one (a reviewer).</summary>
    public async Task<string> CloseAsync(string status, AgentResult result, CancellationToken cancellationToken)
    {
        events.Write(new RunnerEnd(time.GetUtcNow(), status, (long)time.GetElapsedTime(started).TotalMilliseconds, result.CostUsd));
        var report = Path.Combine(sessionDir, $"{stamp}.md");
        await File.WriteAllTextAsync(report, result.Text, cancellationToken);
        return report;
    }

    /// <summary>Ends the journal, writes the report and prints the summary.</summary>
    public async Task FinishAsync(string status, AgentResult result, IEnumerable<string> extraLines, CancellationToken cancellationToken)
    {
        var report = await CloseAsync(status, result, cancellationToken);
        var u = result.Usage;
        Console.WriteLine($"VISE STATUS: {status}");
        Console.WriteLine($"STEPS: {result.Steps}");
        Console.WriteLine($"TOKENS in/cache/out: {u.Input}/{u.CacheRead}/{u.Output}");
        Console.WriteLine($"COST: {result.CostUsd:0.0000} USD");
        if (compactor is { Count: > 0 } compacted)
        {
            Console.WriteLine($"COMPACTED: {compacted.Count} time(s); the journal's context_compact events hold the notes");
        }

        foreach (var line in extraLines)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine($"REPORT: {report}");
    }

    public void Dispose()
    {
        model?.Dispose();
        journal.Dispose();
        http.Dispose();
    }
}
