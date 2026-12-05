using System.CommandLine;
using Vise.Abstractions.Tools;
using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Sessions;
using Vise.Core.Agent;
using Vise.Prompts;
using Vise.Tools.Sandbox;

namespace Vise.Cli.Commands;

/// <summary><c>vise run</c>: an implementer works on the task in its own working copy of the base revision.</summary>
internal static class RunCommand
{
    private const string FinalSnapshotMessage = "Work left unsnapshotted at the end of the run";

    public static Command Create()
    {
        var zone = CommonOptions.Zone();
        var brief = CommonOptions.Brief();
        var provider = CommonOptions.Provider();
        var workspace = CommonOptions.Workspace();
        var baseReference = new Option<string>("--base") { Description = "Revision to start from.", DefaultValueFactory = _ => "HEAD" };
        var command = new Command("run", "Carry out a task in a working copy; publish the result with vise publish.") { zone, brief, provider, workspace, baseReference };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => RunAsync(
            result.GetValue(zone)!, result.GetValue(brief)!, result.GetValue(provider)!, result.WorkspaceOrCurrent(workspace),
            result.GetValue(baseReference)!, cancellationToken)));
        return command;
    }

    private static async Task<int> RunAsync(string zone, FileInfo brief, string provider, DirectoryInfo workspace, string baseReference, CancellationToken cancellationToken)
    {
        if (!brief.Exists)
        {
            throw new ConfigException($"no brief file {brief.FullName}");
        }

        var project = new ProjectPaths(workspace.FullName);
        var sessionDir = project.SessionDir(zone);
        if (SessionFile.Exists(sessionDir))
        {
            throw new ConfigException($"session '{zone}' already exists; choose another zone");
        }

        var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
        var revision = await vcs.ResolveAsync(baseReference, cancellationToken);
        var slot = UserPaths.FromEnvironment().Slot(project.Root, zone);
        if (Directory.Exists(slot) && Directory.EnumerateFileSystemEntries(slot).Any())
        {
            throw new ConfigException($"working copy {slot} is not empty");
        }

        using var runner = new AgentRunner(provider, sessionDir);
        await vcs.MaterializeAsync(revision, slot, cancellationToken);
        var session = WorkSessions.Open(project, sessionDir, slot);
        session.CreateBase($"base {revision}");
        SessionFile.Save(sessionDir, new SessionInfo(zone, "implement", vcs.Name, baseReference, revision, slot, DateTimeOffset.UtcNow));

        var sandbox = new WorkspaceSandbox(slot, WorkspaceSandbox.DefaultHidden);
        var result = await runner.RunAsync(zone, "implement", PromptLibrary.Implement, await File.ReadAllTextAsync(brief.FullName, cancellationToken),
            ToolSets.Implement(sandbox, session), ToolAccess.Write, cancellationToken);

        if (session.Diff().Length > 0)
        {
            TrySnapshot(session, runner);
        }

        var status = result.Status != AgentStatus.Ok
            ? "fail"
            : FinalReport.Status(result.Text) switch { ReportStatus.Done => "ok", ReportStatus.Blocked => "blocked", _ => "unreported" };
        var snapshots = WorkSessions.Snapshots(sessionDir).All().Count - 1;
        await runner.FinishAsync(status, result, [$"SNAPSHOTS: {snapshots}", $"WORKING COPY: {slot}"], cancellationToken);
        return status == "ok" ? 0 : 1;
    }

    // Changes made after the agent's last snapshot are kept as a snapshot of their own, so nothing is lost on publish.
    private static void TrySnapshot(Snapshots.WorkSession session, AgentRunner runner)
    {
        try
        {
            session.Snapshot(FinalSnapshotMessage);
        }
        catch (InvalidOperationException)
        {
            runner.Warn("no changes after the last snapshot");
        }
    }
}
