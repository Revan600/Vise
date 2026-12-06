using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Sessions;
using Vise.Review;

namespace Vise.Cli.Running;

/// <param name="EndStatus">Stopped or stalled from outside, else null.</param>
/// <param name="Journals">The run's journals: the host's and the reviewer's.</param>
internal sealed record ReviewOutcome(ReviewGate Gate, string? EndStatus, string? EndReason, IReadOnlyList<string> Journals);

/// <summary>One blind review round of a session's work as it is (<c>vise review</c>, the reviewer bench).</summary>
internal static class ReviewRun
{
    /// <param name="adopt">Files to take into the session's work before the review (the bench's entry), or null.</param>
    public static async Task<ReviewOutcome> RunAsync(
        ProjectPaths project, string zone, string provider, IReadOnlyDictionary<string, byte[]?>? adopt, CancellationToken cancellationToken)
    {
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
        if (adopt is not null)
        {
            opened.Session.Adopt(adopt);
        }

        var gate = Reviews.Create(config, zone, sessionDir, provider, opened.Tools, opened.Session, new ProjectPrompts(project, config, host), info.Briefs,
            control, rounds: 1)!;
        try
        {
            await gate.CheckAsync("", control.Token);
        }
        catch (OperationCanceledException) when (control.EndStatus is not null)
        {
            // The outcome says it ended from outside.
        }

        return new ReviewOutcome(gate, control.EndStatus, control.EndReason, [.. control.JournalFiles]);
    }
}
