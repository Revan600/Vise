using System.CommandLine;
using Vise.Abstractions.Tools;
using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Core.Agent;
using Vise.Prompts;
using Vise.Tools.Sandbox;

namespace Vise.Cli.Commands;

/// <summary><c>vise research</c>: answers a question by reading the workspace; changes nothing.</summary>
internal static class ResearchCommand
{
    public static Command Create()
    {
        var zone = CommonOptions.Zone();
        var brief = CommonOptions.Brief();
        var provider = CommonOptions.Provider();
        var workspace = CommonOptions.Workspace();
        var command = new Command("research", "Answer a question about the workspace by reading it.") { zone, brief, provider, workspace };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => RunAsync(
            result.GetValue(zone)!, result.GetValue(brief)!, result.GetValue(provider)!, result.WorkspaceOrCurrent(workspace), cancellationToken)));
        return command;
    }

    private static async Task<int> RunAsync(string zone, FileInfo brief, string provider, DirectoryInfo workspace, CancellationToken cancellationToken)
    {
        if (!brief.Exists)
        {
            throw new ConfigException($"no brief file {brief.FullName}");
        }

        var project = new ProjectPaths(workspace.FullName);
        var sandbox = new WorkspaceSandbox(project.Root, WorkspaceSandbox.DefaultHidden);
        using var runner = new AgentRunner(provider, project.SessionDir(zone));
        var result = await runner.RunAsync(zone, "research", PromptLibrary.Research, await File.ReadAllTextAsync(brief.FullName, cancellationToken),
            ToolSets.Read(sandbox), ToolAccess.Read, cancellationToken);
        var status = result.Status == AgentStatus.Ok ? "ok" : "fail";
        await runner.FinishAsync(status, result, [], cancellationToken);
        return status == "ok" ? 0 : 1;
    }
}
