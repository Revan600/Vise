using System.CommandLine;
using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Sessions;
using Vise.Snapshots;

namespace Vise.Cli.Commands;

/// <summary><c>vise publish</c>: turns a session's snapshots into a branch, one commit per snapshot.</summary>
internal static class PublishCommand
{
    public static Command Create()
    {
        var zone = CommonOptions.Zone();
        var workspace = CommonOptions.Workspace();
        var branch = new Option<string>("--branch") { Description = "Name of the new branch.", Required = true };
        var command = new Command("publish", "Publish a session's work as a new branch.") { zone, branch, workspace };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => RunAsync(
            result.GetValue(zone)!, result.GetValue(branch)!, result.WorkspaceOrCurrent(workspace), cancellationToken)));
        return command;
    }

    private static async Task<int> RunAsync(string zone, string branch, DirectoryInfo workspace, CancellationToken cancellationToken)
    {
        var project = new ProjectPaths(workspace.FullName);
        var sessionDir = project.SessionDir(zone);
        var info = SessionFile.Load(sessionDir);
        var overlay = WorkSessions.Overlay(project, sessionDir, Environments.ReaderJournal(project, ProjectConfigLoader.Load(project.ViseDir)));
        if (overlay.Conflicts.Count > 0)
        {
            throw new ConfigException($"session '{zone}' has unresolved merge conflicts in: {string.Join(", ", overlay.Conflicts)}");
        }

        var commits = new SnapshotPublisher(WorkSessions.Snapshots(sessionDir), WorkSessions.Objects(project), overlay.BaseHashes).Commits();
        if (commits.Count == 0)
        {
            throw new ConfigException($"session '{zone}' has no snapshots to publish");
        }

        var drift = overlay.BaseDrift();
        if (drift.Count > 0)
        {
            await Console.Error.WriteLineAsync($"vise: changed in the workspace since the agent took them: {string.Join(", ", drift)}");
        }

        var head = await ProjectSetup.DetectVcs(project).PublishBranchAsync(info.BaseRevision, branch, commits, cancellationToken);
        Console.WriteLine($"PUBLISHED: {branch} at {head} ({commits.Count} commit{(commits.Count == 1 ? "" : "s")} on {info.BaseRevision})");
        return 0;
    }
}
