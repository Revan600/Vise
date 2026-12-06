using System.CommandLine;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Vise.Cli.Running;
using Vise.Config;
using Vise.Events.Runs;

namespace Vise.Cli.Commands;

/// <summary>
/// <c>vise stop</c>: stops runs of this machine by zone (with <c>*</c>) or by a piece of their zone, workspace or journal.
/// A run is asked first and winds down by itself (its commands killed, its journals ended <c>stopped</c>); one that does
/// not within the grace is killed with every process under it.
/// </summary>
internal static class StopCommand
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

    public static Command Create()
    {
        var zone = new Argument<string?>("zone") { Description = "The zone of the runs to stop; * stands for any characters.", Arity = ArgumentArity.ZeroOrOne };
        var match = new Option<string?>("--match") { Description = "Stop runs whose zone, workspace or journal holds this text." };
        var list = new Option<bool>("--list") { Description = "Show what would be stopped, stop nothing." };
        var command = new Command("stop", "Stop runs of this machine, with every process under them.") { zone, match, list };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => RunAsync(
            result.GetValue(zone), result.GetValue(match), result.GetValue(list), cancellationToken)));
        return command;
    }

    private static async Task<int> RunAsync(string? zone, string? match, bool list, CancellationToken cancellationToken)
    {
        if (zone is null && match is null)
        {
            throw new ConfigException("give a zone or --match");
        }

        var registry = RunControls.Registry();
        var zonePattern = zone is null ? null : new Regex("^" + Regex.Escape(zone).Replace("\\*", ".*", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant);
        var runs = registry.Live().Where(r => (zonePattern?.IsMatch(r.Zone) ?? true)
            && (match is null || r.Zone.Contains(match, StringComparison.Ordinal) || r.Workspace.Contains(match, StringComparison.Ordinal)
                || r.Journals.Any(j => j.Contains(match, StringComparison.Ordinal)))).ToList();
        if (runs.Count == 0)
        {
            Console.WriteLine("vise stop: nothing matches");
            return 1;
        }

        foreach (var run in runs)
        {
            Console.WriteLine($"{run.ProcessId,7} {run.Zone,-24} {run.Started.ToLocalTime():yyyy-MM-dd HH:mm} {run.Workspace}");
        }

        if (list)
        {
            Console.WriteLine("vise stop: --list, nothing stopped");
            return 0;
        }

        foreach (var run in runs)
        {
            registry.RequestStop(run.Id);
        }

        var deadline = DateTime.UtcNow + Grace;
        while (runs.Any(r => registry.Alive(r.Id)) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(Poll, cancellationToken);
        }

        var killed = 0;
        foreach (var run in runs.Where(r => registry.Alive(r.Id) && r.ProcessId != Environment.ProcessId))
        {
            try
            {
                using var process = Process.GetProcessById(run.ProcessId);
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(cancellationToken);
                killed++;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                // Gone meanwhile.
            }
        }

        var marked = runs.SelectMany(r => r.Journals).Count(j => Journals.MarkEnded(j, RunControl.Stopped, DateTimeOffset.UtcNow));
        var left = runs.Count(r => registry.Alive(r.Id));
        Console.WriteLine($"vise stop: {runs.Count} run(s): {runs.Count - killed - left} wound down, {killed} killed, {left} still alive; {marked} journal(s) ended here");
        return left == 0 ? 0 : 2;
    }
}
