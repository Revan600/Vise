using System.CommandLine;
using Vise.Cli.Running;

namespace Vise.Cli.Commands;

/// <summary>
/// <c>vise run</c>: an implementer works on the task in its own layer of changes over the live workspace; nothing is
/// copied and the workspace itself is not touched.
/// </summary>
internal static class RunCommand
{
    public static Command Create()
    {
        var zone = CommonOptions.Zone();
        var brief = CommonOptions.Brief();
        var provider = CommonOptions.Provider();
        var workspace = CommonOptions.Workspace();
        var baseReference = new Option<string>("--base") { Description = "Revision the workspace stands on.", DefaultValueFactory = _ => "HEAD" };
        var reviewProvider = CommonOptions.ReviewProvider();
        var environment = CommonOptions.Environment();
        var command = new Command("run", "Carry out a task; publish the result with vise publish.")
        {
            zone, brief, provider, workspace, baseReference, reviewProvider, environment,
        };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => ImplementRun.RunAsync(
            new ImplementRequest(result.GetValue(zone)!, result.GetValue(brief)!, result.GetValue(provider)!, result.WorkspaceOrCurrent(workspace),
                result.GetValue(baseReference)!, result.GetValue(reviewProvider), Environment: result.GetValue(environment)),
            cancellationToken)));
        return command;
    }
}

/// <summary>
/// <c>vise continue</c>: goes on with a session's work - the saved conversation with what the brief adds, or with
/// <c>--fresh</c> a new conversation on the work as it is - and checks that work by cases (FindWrong) before done.
/// </summary>
internal static class ContinueCommand
{
    public static Command Create()
    {
        var zone = CommonOptions.Zone();
        var brief = new Option<FileInfo?>("--brief") { Description = "Markdown file with follow-up instructions; omit to resume the saved conversation." };
        var provider = CommonOptions.Provider();
        var workspace = CommonOptions.Workspace();
        var reviewProvider = CommonOptions.ReviewProvider();
        var fresh = new Option<bool>("--fresh") { Description = "Start a new conversation on the work instead of taking up the saved one." };
        var environment = CommonOptions.Environment();
        var command = new Command("continue", "Go on with a session's work: resume an interrupted run, rework, or another implementer taking over.")
        {
            zone, brief, provider, workspace, reviewProvider, fresh, environment,
        };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => ImplementRun.RunAsync(
            new ImplementRequest(result.GetValue(zone)!, result.GetValue(brief), result.GetValue(provider)!, result.WorkspaceOrCurrent(workspace),
                "HEAD", result.GetValue(reviewProvider), Continuing: true, Fresh: result.GetValue(fresh), Environment: result.GetValue(environment)),
            cancellationToken)));
        return command;
    }
}
