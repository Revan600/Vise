using System.CommandLine;
using Vise.Abstractions.Tools;
using Vise.Cli.Running;
using Vise.CodeIntel.Text;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Core.Agent;
using Vise.Events.Runs;
using Vise.Prompts;
using Vise.Workspace;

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

    /// <summary>
    /// How a finished run ends: an answer that is still no document after the nudges is unreported, as an implementer's
    /// answer without a STATUS line is, not ok.
    /// </summary>
    internal static string Status(AgentResult result) =>
        result.Status != AgentStatus.Ok ? "fail" : ResearchDocument.Is(result.Text) ? "ok" : "unreported";

    private static async Task<int> RunAsync(string zone, FileInfo brief, string provider, DirectoryInfo workspace, CancellationToken cancellationToken)
    {
        if (!brief.Exists)
        {
            throw new ConfigException($"no brief file {brief.FullName}");
        }

        var project = new ProjectPaths(workspace.FullName);
        var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
        var revision = await vcs.ResolveAsync("HEAD", cancellationToken);
        var config = ProjectConfigLoader.Load(project.ViseDir);
        using var control = RunControls.Start(zone, project.Root, config, cancellationToken);
        using var runner = new AgentRunner(provider, project.SessionDir(zone), control: control);
        var files = ReferenceTrees.Mount(new DirectoryFiles(project.Root, WorkSessions.Paths), project, config);
        var text = new SourceText(config.Code.FallbackEncodings);
        var code = CodeIndexes.Create(project, config, text, () => new Dictionary<string, byte[]?>(), path => SessionContext.TryRead(files, path),
            journal: null, runner, control.Token, vcs);
        var prompts = new ProjectPrompts(project, config, runner);
        AgentResult result;
        try
        {
            result = await runner.RunAsync(zone, "research", prompts.System("research", PromptLibrary.Research), prompts.Brief(brief),
                ToolSets.Read(SessionContext.ToolsOf(project, config, files, code, text, vcs, revision, runner.Warn)), ToolAccess.Read, control.Token, trim: RunControls.Trim(config), nudge: ToolSets.Nudge(config),
                reported: ResearchDocument.Check, compact: RunControls.Compact(config));
        }
        catch (OperationCanceledException) when (control.EndStatus is not null || cancellationToken.IsCancellationRequested)
        {
            result = RunControls.Ended(control, runner);
        }

        var interrupted = control.EndStatus is null && cancellationToken.IsCancellationRequested;
        var status = control.EndStatus ?? (interrupted ? RunControl.Stopped : Status(result));
        await runner.FinishAsync(status, result, [], interrupted ? CancellationToken.None : cancellationToken);
        return status switch { "ok" => 0, RunControl.Stalled or RunControl.Stopped => RunControls.ExitCode(status), _ => 1 };
    }
}
