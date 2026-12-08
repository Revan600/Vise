using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Events.Runs;
using Vise.Review;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>The review gate of a run: its reviewer, the pack of facts and the checks its replies get.</summary>
internal static class Reviews
{
    public const string GateName = "review";

    /// <summary>The gate, or null when no reviewer provider is set: then the work ends unreviewed.</summary>
    public static ReviewGate? Create(
        ProjectConfig config, string zone, string sessionDir, string? provider, ToolContext tools, IWorkChanges work, ProjectPrompts prompts,
        IReadOnlyList<string> hidden, RunControl? control, int? rounds = null, string? outOfScope = null)
    {
        if ((provider ?? config.Review.Provider) is not { Length: > 0 } reviewerProvider)
        {
            return null;
        }

        // The reviewer is blind to the task: briefs that live in the workspace are out of its sight.
        var seen = hidden.Count == 0 ? tools : tools with { Files = new HiddenFiles(tools.Files, hidden.ToHashSet(StringComparer.Ordinal)) };
        var reviewer = new AgentReviewer(zone, reviewerProvider, sessionDir, prompts.Review(), ToolSets.Review(seen, work), control);
        var testFiles = (config.Tests?.Files ?? []).Select(Glob.ToRegex).ToList();
        var assertion = new Regex(config.Tests?.AssertionPattern ?? new TestConfig { Command = "" }.AssertionPattern, RegexOptions.CultureInvariant);
        var pack = config.Review.Pack ? new FactPack(tools.Code, testFiles, assertion, (path, line, ct) => OriginAsync(tools, work, path, line, ct)) : null;
        // Lines are counted where the reviewer reads: a hidden brief has none.
        return new ReviewGate(reviewer, work, pack, testFiles, path => LineCount(seen.Files, path), rounds ?? config.Review.Rounds, outOfScope);
    }

    // The commit that brought a base line, as "abc1234567 2026-11-30 subject"; null when the history cannot say.
    private static async Task<string?> OriginAsync(ToolContext tools, IWorkChanges work, string path, int line, CancellationToken cancellationToken)
    {
        if (work.BaseContent(path) is not { } content)
        {
            return null;
        }

        try
        {
            var blame = await tools.Vcs.BlameAsync(tools.Revision, path, content, line, line, cancellationToken);
            return blame is [{ Revision: { } revision } first, ..]
                ? $"{revision[..Math.Min(10, revision.Length)]} {first.Date} {first.Summary}"
                : null;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // A pack item without its origin is still an item.
            return null;
        }
    }

    private static int? LineCount(IWorkspaceFiles files, string path)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        try
        {
            return files.FileExists(normalized) ? TextFiles.Lines(TextFiles.Decode(files.Read(normalized))).Length : null;
        }
        catch (Exception e) when (e is ToolInputException or IOException or UnauthorizedAccessException)
        {
            // A path the review names that the tools may not read has no lines to check against.
            return null;
        }
    }
}
