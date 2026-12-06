using Vise.Abstractions.Tools;
using Vise.Config.Paths;
using Vise.Config.Providers;
using Vise.Contracts.Events;
using Vise.Core.Agent;
using Vise.Events;
using Vise.Providers;
using Vise.Providers.Http;
using Vise.Tools.Registry;

namespace Vise.Cli.Running;

/// <summary>One agent run of any mode: provider, journal, loop, report and the summary lines.</summary>
internal sealed class AgentRunner : IDisposable
{
    private static readonly TimeSpan ModelTimeout = TimeSpan.FromMinutes(15);

    private readonly TimeProvider time = TimeProvider.System;
    private readonly string sessionDir;
    private readonly string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    private readonly JsonlEventSink events;
    private readonly HttpClient http = new() { Timeout = ModelTimeout };
    private readonly ProviderSettings settings;
    private readonly string apiKey;
    private readonly long started;

    public AgentRunner(string providerName, string sessionDir)
    {
        var userPaths = UserPaths.FromEnvironment();
        settings = ProviderCatalog.Load(userPaths.ProvidersFile).Get(providerName);
        apiKey = new ApiKeyResolver(userPaths, Environment.GetEnvironmentVariable).Resolve(settings);
        this.sessionDir = sessionDir;
        events = new JsonlEventSink(Path.Combine(sessionDir, $"{stamp}.jsonl"));
        started = time.GetTimestamp();
    }

    /// <param name="conversation">Where the conversation is kept as it grows, for a later run to go on with it.</param>
    /// <param name="history">The earlier conversation the task continues.</param>
    public Task<AgentResult> RunAsync(
        string zone, string mode, string system, string task, IEnumerable<ITool> tools, ToolAccess access, CancellationToken cancellationToken,
        IReadOnlyList<Abstractions.Agent.IDoneGate>? gates = null, ConversationLog? conversation = null,
        IReadOnlyList<Abstractions.Conversation.ChatMessage>? history = null) =>
        RunAsync(zone, mode, system, task, new ToolRegistry(tools, access), cancellationToken, gates, conversation: conversation, history: history);

    /// <param name="gateEveryAnswer">Every final answer goes through the gates, not only a report of done (a reviewer's reply).</param>
    public async Task<AgentResult> RunAsync(
        string zone, string mode, string system, string task, IToolSet tools, CancellationToken cancellationToken,
        IReadOnlyList<Abstractions.Agent.IDoneGate>? gates = null, bool gateEveryAnswer = false, ConversationLog? conversation = null,
        IReadOnlyList<Abstractions.Conversation.ChatMessage>? history = null)
    {
        var model = new ModelClientFactory(http, new RetryPolicy(), Warn).Create(settings, apiKey);
        events.Write(new SessionStarted(time.GetUtcNow(), RunEvent.SchemaVersion, zone, mode, settings.Name, settings.Model));
        try
        {
            return await new AgentLoop(model, tools, events, time, gates, gateEveryAnswer)
                .RunAsync(system, task, cancellationToken, history, conversation is null ? null : conversation.Append);
        }
        catch (Abstractions.Models.ProviderException e)
        {
            return new AgentResult(AgentStatus.Failed, e.Message, 0, new(0, 0, 0, 0, 0), 0);
        }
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
        foreach (var line in extraLines)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine($"REPORT: {report}");
    }

    public void Dispose()
    {
        events.Dispose();
        http.Dispose();
    }
}
