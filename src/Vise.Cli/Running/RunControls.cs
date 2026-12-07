using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Contracts.Host;
using Vise.Core.Agent;
using Vise.Events.Runs;

namespace Vise.Cli.Running;

/// <summary>The run control of a command: its entry in the user's registry of runs and its silence limits.</summary>
internal static class RunControls
{
    public const int StalledExit = 4;
    public const int StoppedExit = 5;

    // Time for the run to notice a limit of its own (a model request, a command) and write an event about it.
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    public static RunRegistry Registry() => new(Path.Combine(UserPaths.FromEnvironment().Home, HostFiles.Runs));

    public static RunControl Start(string zone, string workspace, ProjectConfig config, CancellationToken cancellationToken)
    {
        var step = AgentRunner.ModelTimeout + Margin;
        var tests = config.Tests is { } t ? TimeSpan.FromMinutes((config.Build?.TimeoutMinutes ?? 0) + t.TimeoutMinutes) + Margin : step;
        var entry = Registry().Register(zone, workspace, DateTimeOffset.UtcNow);
        return new RunControl(entry, new SilenceLimits(step, tests > step ? tests : step), TimeProvider.System,
            status => Environment.Exit(ExitCode(status)), watch: true, cancellationToken);
    }

    /// <summary>The project's history trimming, or null when it is off.</summary>
    public static TrimSettings? Trim(ProjectConfig config)
    {
        var h = config.History;
        if (h.Trim == HistoryTrim.Off)
        {
            return null;
        }

        // A window no larger than the kept tokens would trim at every step.
        return h.WindowTokens <= 0 || h.WindowTokens > h.KeepTokens
            ? new TrimSettings(h.TriggerTokens, h.KeepTokens, h.MinTokens, h.WindowTokens, Price: h.Trim == HistoryTrim.Price)
            : throw new ConfigException($"history.windowTokens ({h.WindowTokens}) must be larger than history.keepTokens ({h.KeepTokens})");
    }

    /// <summary>The project's compaction near the window, or null when it is off.</summary>
    public static CompactionSettings? Compact(ProjectConfig config) =>
        config.History.Compact is { Enabled: true } c ? new CompactionSettings(c.TailTurns, c.TailTokens, c.ReserveTokens, c.KeepReasoning) : null;

    public static int ExitCode(string status) => status == RunControl.Stalled ? StalledExit : StoppedExit;

    public const string InterruptedReason = "interrupted (Ctrl+C)";

    /// <summary>The result of a run ended from outside (a stop, a stall, Ctrl+C), with the steps and cost it got to.</summary>
    public static AgentResult Ended(RunControl control, AgentRunner runner) =>
        new(AgentStatus.Failed, control.EndReason ?? control.EndStatus ?? InterruptedReason, runner.Progress.Steps, runner.Progress.Usage, runner.Progress.CostUsd);
}
