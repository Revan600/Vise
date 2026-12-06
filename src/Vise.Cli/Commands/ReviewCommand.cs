using System.CommandLine;
using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Sessions;
using Vise.Events.Runs;
using Vise.Review;

namespace Vise.Cli.Commands;

/// <summary><c>vise review</c>: one blind review of a session's work as it is; exit 0 green, 1 findings, 3 no usable review.</summary>
internal static class ReviewCommand
{
    public static Command Create()
    {
        var zone = CommonOptions.Zone();
        var workspace = CommonOptions.Workspace();
        var provider = new Option<string>("--provider") { Description = "The reviewer's provider, from providers.json.", Required = true };
        var command = new Command("review", "Review a session's work blind: the diff, the tests it changed and the facts, never the brief.") { zone, workspace, provider };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => RunAsync(
            result.GetValue(zone)!, result.WorkspaceOrCurrent(workspace), result.GetValue(provider)!, cancellationToken)));
        return command;
    }

    private static async Task<int> RunAsync(string zone, DirectoryInfo workspace, string provider, CancellationToken cancellationToken)
    {
        var outcome = await ReviewRun.RunAsync(new ProjectPaths(workspace.FullName), zone, provider, adopt: null, cancellationToken);
        if (outcome.EndStatus is { } ended)
        {
            Console.WriteLine($"VISE STATUS: {ended} ({outcome.EndReason})");
            return RunControls.ExitCode(ended);
        }

        var gate = outcome.Gate;
        foreach (var line in gate.Lines)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine($"REVIEW COST: {gate.CostUsd:0.0000} USD");
        return gate.State switch { ReviewState.Green => 0, ReviewState.Open => 1, _ => 3 };
    }
}
