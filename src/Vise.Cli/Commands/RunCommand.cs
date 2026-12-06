using System.CommandLine;
using Vise.Abstractions.Tools;
using Vise.Cli.Running;
using Vise.CodeIntel.Text;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Sessions;
using Vise.Core.Agent;
using Vise.Prompts;
using Vise.Review;
using Vise.Testing;

namespace Vise.Cli.Commands;

/// <summary>
/// <c>vise run</c>: an implementer works on the task in its own layer of changes over the live workspace; nothing is
/// copied and the workspace itself is not touched.
/// </summary>
internal static class RunCommand
{
    private const string FinalSnapshotMessage = "Work left unsnapshotted at the end of the run";

    public static Command Create()
    {
        var zone = CommonOptions.Zone();
        var brief = CommonOptions.Brief();
        var provider = CommonOptions.Provider();
        var workspace = CommonOptions.Workspace();
        var baseReference = new Option<string>("--base") { Description = "Revision the workspace stands on.", DefaultValueFactory = _ => "HEAD" };
        var reviewProvider = CommonOptions.ReviewProvider();
        var command = new Command("run", "Carry out a task; publish the result with vise publish.") { zone, brief, provider, workspace, baseReference, reviewProvider };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => RunAsync(
            result.GetValue(zone)!, result.GetValue(brief)!, result.GetValue(provider)!, result.WorkspaceOrCurrent(workspace),
            result.GetValue(baseReference)!, result.GetValue(reviewProvider), cancellationToken)));
        return command;
    }

    private static async Task<int> RunAsync(
        string zone, FileInfo brief, string provider, DirectoryInfo workspace, string baseReference, string? reviewProvider, CancellationToken cancellationToken)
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
        var localChanges = await vcs.LocalChangesAsync(cancellationToken);

        using var runner = new AgentRunner(provider, sessionDir);
        if (localChanges.Count > 0)
        {
            runner.Warn($"the workspace has {localChanges.Count} uncommitted change(s); a file the agent changes carries them into its commit");
        }

        var config = ProjectConfigLoader.Load(project.ViseDir);
        var readerJournal = Environments.ReaderJournal(project, config);
        var session = WorkSessions.Open(project, sessionDir, readerJournal);
        session.EnsureBase();
        SessionFile.Save(sessionDir, new SessionInfo(zone, "implement", vcs.Name, project.Root, baseReference, revision, DateTimeOffset.UtcNow));

        var environment = Environments.Create(project, config, sessionDir, runner.Warn);
        var tests = config.Tests is null ? null : new TestRunner(config, environment, Path.Combine(sessionDir, "test-results"));
        var text = new SourceText(config.Code.FallbackEncodings);
        var files = ReferenceTrees.Mount(session.Files, project, config);
        var code = CodeIndexes.Create(project, config, text,
            () => session.Files.Changes().ToDictionary(c => c.Key, c => c.Value is null ? null : session.Files.Read(c.Key), StringComparer.Ordinal),
            path => files.FileExists(path) ? files.Read(path) : null, readerJournal, runner, cancellationToken);
        var context = new ToolContext(files, code, text, vcs, revision);
        ITool[] tools = [.. ToolSets.Implement(context, session), .. tests is null ? [] : new ITool[] { new RunTestsTool(tests, session) }];
        var baseKey = $"{revision}|{string.Join(',', localChanges)}";
        var prompts = new ProjectPrompts(project, config, runner);
        var review = Reviews.Create(config, zone, sessionDir, reviewProvider, context, session, prompts);
        var gates = Gates.Create(project, config, tests, session, baseKey, review);
        if (tests is null)
        {
            runner.Warn("the project configures no tests (.vise/vise.json): done is accepted without a full run");
        }

        var reviewListed = config.Gates.Contains(Reviews.GateName);
        if (reviewListed && review is null)
        {
            runner.Warn("no reviewer provider (review.provider in .vise/vise.json or --review-provider): the work will end unreviewed");
        }

        var task = prompts.Brief(brief);
        if (tests is not null && await BaseCheck.RunAsync(task, config, code, tests, cancellationToken) is { } baseCheck)
        {
            task += "\n\n" + baseCheck;
        }

        var result = await runner.RunAsync(zone, "implement", prompts.System("implement", PromptLibrary.Implement), task,
            tools, ToolAccess.Write, cancellationToken, gates);

        // Changes made after the agent's last snapshot become a snapshot of their own, so nothing is lost on publish.
        session.SnapshotIfChanged(FinalSnapshotMessage);
        var drift = session.Files.BaseDrift();
        if (drift.Count > 0)
        {
            runner.Warn($"changed in the workspace while the agent worked on them: {string.Join(", ", drift)}");
        }

        var status = result.Status switch
        {
            AgentStatus.Failed => "fail",
            AgentStatus.Blocked => "blocked",
            _ => FinalReport.Status(result.Text) switch { ReportStatus.Done => "ok", ReportStatus.Blocked => "blocked", _ => "unreported" },
        };

        // ok means the review is green too; a listed review that never gave a usable answer leaves the work unreviewed.
        if (status == "ok" && reviewListed && review?.State is not ReviewState.Green)
        {
            status = Unreviewed;
        }

        var snapshots = WorkSessions.Snapshots(sessionDir).All().Count - 1;
        List<string> lines = [$"SNAPSHOTS: {snapshots}", $"CHANGED FILES: {session.Files.Changes().Count}"];
        if (review is not null)
        {
            lines.AddRange(review.Lines);
            lines.Add($"REVIEW COST: {review.CostUsd:0.0000} USD");
        }

        await runner.FinishAsync(status, result, lines, cancellationToken);
        return status switch { "ok" => 0, Unreviewed => UnreviewedExit, _ => 1 };
    }

    private const string Unreviewed = "unreviewed";
    private const int UnreviewedExit = 3;
}
