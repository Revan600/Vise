using Vise.Abstractions.Agent;
using Vise.Abstractions.Tools;
using Vise.Events.Runs;
using Vise.Review;
using Vise.Tools.Registry;

namespace Vise.Cli.Running;

/// <summary>
/// A review conversation on its own provider and journal (<c>review/round-N</c> in the session): read-only tools that note
/// what it opens, and a gate that sends a reply out of form back to it, a few times at most.
/// </summary>
internal sealed class AgentReviewer(string zone, string provider, string sessionDir, string system, IReadOnlyList<ITool> tools, RunControl? control) : IReviewer
{
    public const int FormRetries = 3;
    private int round;

    public async Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, CancellationToken cancellationToken)
    {
        round++;
        using var runner = new AgentRunner(provider, Path.Combine(sessionDir, "review", $"round-{round}"), pooled: false, control);
        var tracker = new ReadTracker(new ToolRegistry(tools, ToolAccess.Read));
        var form = new FormGate(check, tracker);
        Core.Agent.AgentResult result;
        try
        {
            result = await runner.RunAsync($"{zone}/review", "review", system, task, tracker, cancellationToken, [form], gateEveryAnswer: true);
        }
        catch (OperationCanceledException)
        {
            // A stop or Ctrl+C: the reviewer's journal still ends, with what it got to.
            var progress = runner.Progress;
            await runner.CloseAsync(RunControl.Stopped,
                new Core.Agent.AgentResult(Core.Agent.AgentStatus.Failed, RunControl.Stopped, progress.Steps, progress.Usage, progress.CostUsd), CancellationToken.None);
            throw;
        }

        // A reply still out of form after its retries is no review: its journal says so, and its problems go up.
        var outOfForm = form.Unresolved.Count > 0;
        var status = outOfForm ? "unusable" : result.Status == Core.Agent.AgentStatus.Ok ? "ok" : "fail";
        await runner.CloseAsync(status, result, CancellationToken.None);
        var unresolved = outOfForm ? form.Unresolved
            : result.Status == Core.Agent.AgentStatus.Ok ? [] : [$"the review run failed: {result.Text}"];
        return new ReviewReply(result.Text, unresolved, result.CostUsd, result.Steps);
    }

    internal sealed class FormGate(ReviewCheck check, ReadTracker tracker) : IDoneGate
    {
        private int refusals;

        public string Name => "review-form";

        public IReadOnlyList<string> Unresolved { get; private set; } = [];

        public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
        {
            var problems = check(report, tracker.Opened);
            Unresolved = problems;
            if (problems.Count == 0)
            {
                return Task.FromResult(GateVerdict.Pass("the review is taken"));
            }

            if (++refusals > FormRetries)
            {
                return Task.FromResult(GateVerdict.Stop("the review stays out of form after " + FormRetries + " retries:\n- " + string.Join("\n- ", problems)));
            }

            return Task.FromResult(GateVerdict.Refuse("Your review is not taken yet. Fix these and give the whole reply again:\n- " + string.Join("\n- ", problems)));
        }
    }
}
