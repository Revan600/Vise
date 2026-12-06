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
        var project = new ProjectPaths(workspace.FullName);
        var sessionDir = project.SessionDir(zone);
        if (!SessionFile.Exists(sessionDir))
        {
            throw new ConfigException($"no session '{zone}' to review");
        }

        var info = SessionFile.Load(sessionDir);
        var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
        var config = ProjectConfigLoader.Load(project.ViseDir);
        using var control = RunControls.Start(zone, project.Root, config, cancellationToken);
        using var host = new AgentRunner(provider, Path.Combine(sessionDir, "review"), pooled: false, control);
        var opened = SessionContext.Open(project, config, sessionDir, vcs, info.BaseRevision, host, control.Token);
        var gate = Reviews.Create(config, zone, sessionDir, provider, opened.Tools, opened.Session, new ProjectPrompts(project, config, host), info.Briefs,
            control, rounds: 1)!;

        try
        {
            await gate.CheckAsync("", control.Token);
        }
        catch (OperationCanceledException) when (control.EndStatus is not null)
        {
            Console.WriteLine($"VISE STATUS: {control.EndStatus} ({control.EndReason})");
            return RunControls.ExitCode(control.EndStatus);
        }
        foreach (var line in gate.Lines)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine($"REVIEW COST: {gate.CostUsd:0.0000} USD");
        return gate.State switch { ReviewState.Green => 0, ReviewState.Open => 1, _ => 3 };
    }
}
