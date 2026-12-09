using Vise.Abstractions.Conversation;
using Vise.Abstractions.Tools;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Sessions;
using Vise.Contracts.Events;
using Vise.Core.Agent;
using Vise.Events.Runs;
using Vise.Prompts;
using Vise.Review;
using Vise.Tools.Files;
using Vise.Testing;
using Vise.Testing.Gates;

namespace Vise.Cli.Running;

/// <param name="Continuing">The session exists and holds earlier work: go on with it instead of starting one.</param>
/// <param name="Fresh">When continuing, start a new conversation instead of taking up the saved one.</param>
internal sealed record ImplementRequest(
    string Zone, FileInfo? Brief, string Provider, DirectoryInfo Workspace, string BaseReference, string? ReviewProvider, bool Continuing = false, bool Fresh = false,
    string? Environment = null);

/// <summary>
/// An implementer's run, new (<c>vise run</c>) or going on with a session's work (<c>vise continue</c>): the work lives in
/// the session's layer of changes over the live workspace, the gates decide when "done" is accepted, and the conversation is
/// kept for the next run.
/// </summary>
internal static class ImplementRun
{
    private const string FinalSnapshotMessage = "Work left unsnapshotted at the end of the run";
    private const string ConversationFile = "conversation.jsonl";
    private const string Unreviewed = "unreviewed";
    private const int UnreviewedExit = 3;

    public static async Task<int> RunAsync(ImplementRequest request, CancellationToken cancellationToken)
    {
        if (request.Brief is { } briefFile && !briefFile.Exists)
        {
            throw new ConfigException($"no brief file {briefFile.FullName}");
        }

        if (!request.Continuing && request.Brief is null)
        {
            throw new ConfigException("a brief file is required");
        }

        if (request.Continuing && request.Fresh && request.Brief is null)
        {
            throw new ConfigException("--fresh starts a new conversation and needs --brief");
        }

        var project = new ProjectPaths(request.Workspace.FullName);
        var sessionDir = project.SessionDir(request.Zone);
        var exists = SessionFile.Exists(sessionDir);
        if (exists != request.Continuing)
        {
            throw new ConfigException(request.Continuing
                ? $"no session '{request.Zone}' to continue; start it with vise run"
                : $"session '{request.Zone}' already exists; choose another zone, or vise continue it");
        }

        var conversation = new ConversationLog(Path.Combine(sessionDir, ConversationFile));
        var history = request.Continuing && !request.Fresh ? conversation.Load() : [];
        if (request.Brief is null && history.Count == 0)
        {
            throw new ConfigException($"session '{request.Zone}' has no saved conversation to resume; pass --brief");
        }

        var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
        var info = request.Continuing ? SessionFile.Load(sessionDir) : null;
        var revision = info?.BaseRevision ?? await vcs.ResolveAsync(request.BaseReference, cancellationToken);
        var localChanges = await vcs.LocalChangesAsync(cancellationToken);

        var config = ProjectConfigLoader.Load(project.ViseDir);
        Environments.Choose(config, request.Environment);
        using var control = RunControls.Start(request.Zone, project.Root, config, cancellationToken);
        var token = control.Token;
        using var runner = new AgentRunner(request.Provider, sessionDir, control: control);
        if (localChanges.Count > 0)
        {
            runner.Warn($"the workspace has {localChanges.Count} uncommitted change(s); a file the agent changes carries them into its commit");
        }

        var opened = SessionContext.Open(project, config, sessionDir, vcs, revision, runner, token);
        var session = opened.Session;
        info ??= new SessionInfo(request.Zone, "implement", vcs.Name, project.Root, request.BaseReference, revision, DateTimeOffset.UtcNow);
        if (request.Brief is not null && Inside(project, request.Brief) is { } briefPath && !info.Briefs.Contains(briefPath))
        {
            info.Briefs.Add(briefPath);
        }

        SessionFile.Save(sessionDir, info);

        var currentInfo = info;
        session.AfterMergeAsync = async (merged, ct) =>
        {
            if (merged.Rebased.Count > 0)
            {
                runner.Record(new RunNote(DateTimeOffset.UtcNow, $"rebased {merged.Rebased.Count} file(s) onto latest workspace: {string.Join(", ", merged.Rebased)}"));
            }

            if (merged.Conflicts.Count > 0)
            {
                runner.Warn($"merge conflict(s) with updated workspace: {string.Join(", ", merged.Conflicts)}");
                return;
            }

            if (session.Files.BaseDrift().Count == 0 && currentInfo.BaseReference.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
            {
                var head = await vcs.ResolveAsync("HEAD", ct);
                if (head.Length > 0 && head != currentInfo.BaseRevision && session.Files.BaseDrift().Count == 0)
                {
                    currentInfo = currentInfo with { BaseRevision = head };
                    SessionFile.Save(sessionDir, currentInfo);
                    runner.Record(new RunNote(DateTimeOffset.UtcNow, $"advanced session base to {head[..Math.Min(10, head.Length)]}"));
                }
            }
        };

        var startupNote = "";
        if (request.Continuing)
        {
            var startupMerge = await session.MergeOntoLatestBaseAsync(token);
            if (startupMerge.Conflicts.Count > 0)
            {
                startupNote = "\n\n# Workspace conflicts\n\n"
                    + (startupMerge.Rebased.Count > 0 ? $"Cleanly rebased onto updated workspace: {string.Join(", ", startupMerge.Rebased)}.\n" : "")
                    + $"The workspace moved while this session was paused, and these files conflict: {string.Join(", ", startupMerge.Conflicts)}. "
                    + "Their base has been moved to the workspace's current version; for text conflicts, git-style markers "
                    + "(<<<<<<< your changes / ======= / >>>>>>> workspace) were written into the files. "
                    + "Read them (or call read with from: \"workspace\") and resolve every conflict before building.";
            }
            else if (startupMerge.Rebased.Count > 0)
            {
                startupNote = "\n\n# Workspace updates\n\n"
                    + $"These files were cleanly rebased onto the updated workspace before this run started: {string.Join(", ", startupMerge.Rebased)}. "
                    + "Re-read them before making further edits.";
            }
        }

        var environment = Environments.Create(project, config, vcs, sessionDir, runner.Warn);
        var tests = config.Tests is null ? null : new TestRunner(config, environment, Path.Combine(sessionDir, "test-results"));
        var context = opened.Tools with { Revision = currentInfo.BaseRevision, CurrentRevision = () => currentInfo.BaseRevision };
        var code = opened.Code;
        var testRuns = new TestRunMemory();
        var classes = new TestClassNames(code, [.. (config.Tests?.Files ?? []).Select(Glob.ToRegex)]);
        var assertions = config.Gates.Contains(TestChangesGate.GateName) && config.Tests is { } testConfig ? new AssertionChanges(session, testConfig) : null;
        var tools = ToolSets.Implement(context, session, tests is null ? null : new RunTestsTool(tests, session, testRuns, classes.Refusal), assertions);
        var prompts = new ProjectPrompts(project, config, runner);
        var brief = request.Brief is null ? null : prompts.Brief(request.Brief);
        var originalBrief = history.Count > 0 ? history[0].Content.OfType<TextBlock>().FirstOrDefault()?.Text : null;
        var outOfScope = BriefScope.Extract(originalBrief, brief);
        var review = Reviews.Create(config, request.Zone, sessionDir, request.ReviewProvider, context, session, prompts, info.Briefs, control, outOfScope: outOfScope);

        if (tests is null)
        {
            runner.Warn("the project configures no tests (.vise/vise.json): done is accepted without a full run");
        }

        var reviewListed = config.Gates.Contains(Reviews.GateName);
        if (reviewListed && review is null)
        {
            runner.Warn("no reviewer provider (review.provider in .vise/vise.json or --review-provider): the work will end unreviewed");
        }

        if (request.Continuing && request.Fresh && conversation.Exists)
        {
            File.Move(conversation.Path, Path.Combine(sessionDir, $"conversation-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl"));
        }

        var doNotTouchBrief = brief ?? originalBrief ?? "";
        var gates = Gates.Create(project, config, tests, session,
            async ct =>
            {
                var head = currentInfo.BaseReference.Equals("HEAD", StringComparison.OrdinalIgnoreCase)
                    ? await vcs.ResolveAsync("HEAD", ct)
                    : currentInfo.BaseRevision;
                var local = await vcs.LocalChangesAsync(ct);
                return $"{head}|{string.Join(',', local)}";
            },
            review, new DoNotTouchGate(doNotTouchBrief, session, code), testRuns, assertions);
        var task = (!request.Continuing ? brief!
            : brief is null ? Resume()
            : history.Count > 0 ? Rework(brief)
            : GoOn(brief, session.Files.Changes().Keys)) + startupNote;
        AgentResult result;
        IReadOnlyList<ShownLines> shown = [];
        try
        {
            if (!request.Continuing && config.Prompts.PreloadChars > 0)
            {
                var (preloaded, held, preloadedLines) = await Preload.BuildAsync(brief!, context, config, config.Prompts.PreloadChars, token);
                if (held.Count > 0)
                {
                    task += "\n\n" + preloaded;
                    shown = preloadedLines;
                    runner.Record(new RunNote(DateTimeOffset.UtcNow, $"preloaded {held.Count} target(s) the brief names, {preloaded.Length} chars: {string.Join(", ", held)}"));
                }
            }

            if (brief is not null && tests is not null && await BaseCheck.RunAsync(brief, config, code, tests, token) is { } baseCheck)
            {
                task += "\n\n" + baseCheck;
            }

            result = await runner.RunAsync(request.Zone, request.Continuing ? "continue" : "implement", prompts.System("implement", PromptLibrary.Implement), task,
                tools, ToolAccess.Write, token, gates, conversation, history, RunControls.Trim(config), ToolSets.Nudge(config), shown,
                FinalReport.Check, RunControls.Compact(config), () => WorkState(session, testRuns));
        }
        catch (OperationCanceledException) when (control.EndStatus is not null || cancellationToken.IsCancellationRequested)
        {
            result = RunControls.Ended(control, runner);
        }

        // Ctrl+C: the run winds down as a stop does, keeping its work and its end in the journal.
        var interrupted = control.EndStatus is null && cancellationToken.IsCancellationRequested;

        // Changes made after the agent's last snapshot become a snapshot of their own, so nothing is lost on publish.
        session.SnapshotIfChanged(FinalSnapshotMessage);
        var drift = session.Files.BaseDrift();
        if (drift.Count > 0)
        {
            runner.Warn($"changed in the workspace while the agent worked on them: {string.Join(", ", drift)}");
        }

        var status = control.EndStatus ?? (interrupted ? RunControl.Stopped : null) ?? result.Status switch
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

        await runner.FinishAsync(status, result, lines, interrupted ? CancellationToken.None : cancellationToken);
        return status switch { "ok" => 0, Unreviewed => UnreviewedExit, RunControl.Stalled or RunControl.Stopped => RunControls.ExitCode(status), _ => 1 };
    }

    private static string? Inside(ProjectPaths project, FileInfo file)
    {
        var relative = Path.GetRelativePath(project.Root, file.FullName).Replace('\\', '/');
        // "..brief.md" is a file of the root; "../brief.md" is outside it.
        return relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative;
    }

    // Resuming an interrupted conversation without a new brief: continue the earlier work to the same final report.
    private static string Resume() =>
        "# Resume\n\nThe earlier run stopped before it finished. Continue your work from where the conversation above left off, "
        + "check anything that may have been interrupted, and give the same final report when done.";

    // The saved conversation is above the task: the agent knows its work, and checks it once more before done.
    private static string Rework(string brief) =>
        "# Rework\n\nYour earlier conversation on this work is above. Do what follows, then give the same final report.\n\n"
        + brief + "\n\n" + PromptLibrary.FindWrong.Replace("the work already in this session", "your work before you report done", StringComparison.Ordinal);

    private const int MaxWorkStateChars = 4_000;

    // What a compaction's state block takes from the files and the test runs, not from the calls: the work against its
    // base as it is now (a restore or a file the build wrote shows here) and the tests that failed at their last run.
    internal static string WorkState(Vise.Abstractions.Work.IWorkChanges work, TestRunMemory tests)
    {
        var diff = work.Diff();
        var stat = diff.Length == 0 ? "no changes" : Vise.Tools.Work.ChangesTool.Stat(diff).TrimEnd();
        if (stat.Length > MaxWorkStateChars)
        {
            var line = stat.LastIndexOf('\n', MaxWorkStateChars);
            stat = stat[..(line > 0 ? line : MaxWorkStateChars)] + "\n  [the list is cut; changes shows it whole]";
        }

        var text = new System.Text.StringBuilder("the work against its base now (from the files): ").Append(stat).Append('\n');
        if (tests.Runs > 0)
        {
            var failing = tests.Failing;
            text.Append($"tests failing at their last run ({failing.Count}): ").Append(failing.Count == 0 ? "none" : string.Join(", ", failing.Take(20)))
                .Append(failing.Count > 20 ? $" and {failing.Count - 20} more" : "").Append($"; passing at their last run: {tests.Passing}\n");
        }

        return text.ToString();
    }

    // A new conversation on work someone else did: say so, or the model takes the brief for a blank start.
    private static string GoOn(string brief, IEnumerable<string> changed) =>
        brief + "\n\n# The work as you find it\n\nThis session already holds earlier work by another implementer, whose conversation you "
        + $"do not have. It changes: {string.Join(", ", changed.Take(30))}. Read it first (changes shows the diff against the base). "
        + "The brief above is what is still to do on top of it; keep what was done only where the check below shows it right.\n\n"
        + PromptLibrary.FindWrong;
}
