using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Events.Runs;
using Vise.Review;
using Vise.Snapshots.Diff;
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

        var maxRounds = rounds ?? config.Review.Rounds;
        var continueSession = config.Review.ContinueSession && maxRounds > 1;
        // The reviewer is blind to the task: briefs that live in the workspace are out of its sight,
        // and the reviewer sees only the overlay/base, never live post-base workspace moves via from: "workspace".
        var seen = (hidden.Count == 0 ? tools : tools with { Files = new HiddenFiles(tools.Files, hidden.ToHashSet(StringComparer.Ordinal)) })
            with { LiveFiles = null };
        var reviewer = new AgentReviewer(zone, reviewerProvider, sessionDir, prompts.Review(), ToolSets.Review(seen, work), control, config, continueSession);
        var testFiles = (config.Tests?.Files ?? []).Select(Glob.ToRegex).ToList();
        var assertion = new Regex(config.Tests?.AssertionPattern ?? new TestConfig { Command = "" }.AssertionPattern, RegexOptions.CultureInvariant);
        var pack = config.Review.Pack ? new FactPack(tools.Code, testFiles, assertion, (path, line, ct) => OriginAsync(tools, work, path, line, ct)) : null;
        var diffHandler = new TextDiffHandler();
        Func<IReadOnlyList<FileDiff>, IReadOnlyList<string>, CancellationToken, Task<ReviewPreloadResult>>? preload =
            continueSession && config.Review.DeltaPreloadChars > 0
                ? (files, facts, ct) => ReviewPreload.BuildAsync(files, facts, testFiles, seen, config, config.Review.DeltaPreloadChars, ct)
                : null;
        // Lines are counted where the reviewer reads: a hidden brief has none.
        return new ReviewGate(reviewer, work, pack, testFiles, path => LineCount(seen.Files, path), maxRounds, outOfScope,
            continueSession: continueSession,
            diffBetween: (previous, current) => DeltaDiff(previous, current, work, seen.Files, diffHandler),
            preload: preload);
    }

    // Unified diff between two snapshots of pending changes (for round 2+ delta review).
    private static string DeltaDiff(
        IReadOnlyDictionary<string, byte[]?> previous, IReadOnlyDictionary<string, byte[]?> current,
        IWorkChanges work, IWorkspaceFiles seenFiles, TextDiffHandler diffHandler)
    {
        var output = new StringBuilder();
        foreach (var path in previous.Keys.Union(current.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (seenFiles.Hidden(path))
            {
                continue;
            }

            var before = previous.TryGetValue(path, out var prevBytes) ? prevBytes : work.BaseContent(path);
            var after = current.TryGetValue(path, out var currBytes) ? currBytes : ReadCurrent(seenFiles, path);
            if (SameBytes(before, after))
            {
                continue;
            }

            if (diffHandler.CanDiff(path, before, after))
            {
                output.Append(diffHandler.Diff(path, before, after));
            }
            else
            {
                output.Append("diff --git a/").Append(path).Append(" b/").Append(path).Append('\n')
                    .Append("Binary files a/").Append(path).Append(" and b/").Append(path).Append(" differ\n");
            }
        }

        return output.ToString();
    }

    private static byte[]? ReadCurrent(IWorkspaceFiles files, string path)
    {
        try
        {
            return files.FileExists(path) ? files.Read(path) : null;
        }
        catch (Exception e) when (e is ToolInputException or FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static bool SameBytes(byte[]? a, byte[]? b) =>
        a is null && b is null || (a is not null && b is not null && a.AsSpan().SequenceEqual(b));

    // The commit that brought a base line, as "abc1234567 2026-11-30 subject"; null when the history cannot say.
    private static async Task<string?> OriginAsync(ToolContext tools, IWorkChanges work, string path, int line, CancellationToken cancellationToken)
    {
        if (work.BaseContent(path) is not { } content)
        {
            return null;
        }

        try
        {
            var currentRev = tools.CurrentRevision?.Invoke() ?? tools.Revision;
            var blame = await tools.Vcs.BlameAsync(currentRev, path, content, line, line, cancellationToken);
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
