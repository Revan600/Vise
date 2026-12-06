using Vise.Bench;
using Vise.Bench.Review;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Sessions;
using Vise.Review;

namespace Vise.Cli.Running;

/// <summary>
/// The reviewer bench: every entry's work reviewed blind by one provider in a workspace of its own (a clone at the
/// entry's base with the project's current <c>.vise</c>), the summary of each review written as
/// <c>&lt;label&gt;/out-&lt;entry&gt;-&lt;provider&gt;.txt</c>, then all of it scored.
/// </summary>
internal static class BenchReview
{
    private const string Zone = "bench";

    /// <param name="runs">Repeats: one label folder each, <c>&lt;label&gt;-r&lt;n&gt;</c> when more than one.</param>
    /// <param name="reviewPrompt">A variant of the project's review prompt (<c>.vise/review.md</c>), or null.</param>
    public static async Task<string> RunAsync(
        ProjectPaths project, string label, string provider, IReadOnlyList<string> only, int runs, int parallel, FileInfo? reviewPrompt,
        Action<string> progress, CancellationToken cancellationToken)
    {
        var all = BenchEntries.Load(Paths.EntriesFile(project));
        var entries = all.Where(e => only.Count == 0 || only.Contains(e.Name)).ToList();
        if (entries.Count == 0)
        {
            throw new ConfigException($"no bench entries{(only.Count > 0 ? " named " + string.Join(", ", only) : "")} in {Paths.EntriesFile(project)}");
        }

        if (entries.FirstOrDefault(e => e.Base is null || e.Work is null) is { } incomplete)
        {
            throw new ConfigException($"bench entry '{incomplete.Name}' needs both base and work revisions");
        }

        var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
        var root = Paths.RunsRoot(project);
        var labels = runs <= 1 ? [label] : Enumerable.Range(1, runs).Select(n => $"{label}-r{n}").ToList();
        using var gate = new SemaphoreSlim(Math.Max(1, parallel));
        await Task.WhenAll(labels.SelectMany(l => entries.Select(async entry =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var line = await ReviewEntryAsync(project, vcs, Path.Combine(root, l), entry, provider, reviewPrompt, cancellationToken);
                progress($"{l} {entry.Name}: {line}");
            }
            finally
            {
                gate.Release();
            }
        })));

        return ReviewScore.Score(root, labels, all).Text;
    }

    private static async Task<string> ReviewEntryAsync(
        ProjectPaths project, Abstractions.Vcs.IVcs vcs, string folder, BenchEntry entry, string provider, FileInfo? reviewPrompt,
        CancellationToken cancellationToken)
    {
        var outcome = await ReviewOfRevisionsAsync(project, vcs, Path.Combine(folder, "work", $"{entry.Name}-{provider}"), Zone, entry.Base!, entry.Work!,
            provider, reviewPrompt, cancellationToken);
        var review = outcome.Gate;
        var reviewer = outcome.Journals.Where(j => j.Contains($"{Path.DirectorySeparatorChar}round-", StringComparison.Ordinal)).LastOrDefault();
        var error = outcome.EndStatus is { } ended ? $"{ended}: {outcome.EndReason}"
            : review.State is ReviewState.Unusable or ReviewState.NotRun ? string.Join("; ", review.Lines)
            : null;
        var text = ReviewOutput.Write(provider, error, [.. review.Findings.Select(f => new BenchFinding(f.Id, f.Class, f.Where, f.What))], review.Facts,
            reviewer is null ? null : JournalStats.Of(reviewer), review.CostUsd);
        await File.WriteAllTextAsync(Path.Combine(folder, $"out-{entry.Name}-{provider}.txt"), text, cancellationToken);
        return text[..text.IndexOf('\n', StringComparison.Ordinal)];
    }

    /// <summary>
    /// A blind review of the work between two revisions, in a workspace of its own: a clone at the base with the project's
    /// current <c>.vise</c> (whatever the base held), the work taken into a session there.
    /// </summary>
    public static async Task<ReviewOutcome> ReviewOfRevisionsAsync(
        ProjectPaths project, Abstractions.Vcs.IVcs vcs, string workspace, string zone, string baseReference, string workReference, string provider,
        FileInfo? reviewPrompt, CancellationToken cancellationToken)
    {
        // Names of the project's branches are not the clone's: revisions are resolved where they were written.
        var baseRevision = await vcs.ResolveAsync(baseReference, cancellationToken);
        var workRevision = await vcs.ResolveAsync(workReference, cancellationToken);
        if (baseRevision.Length == 0 || workRevision.Length == 0)
        {
            throw new ConfigException($"no revision {(baseRevision.Length == 0 ? baseReference : workReference)}");
        }

        Paths.DeleteTree(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(workspace)!);
        await vcs.CloneAsync(baseRevision, workspace, cancellationToken);
        var clone = new ProjectPaths(workspace);
        Directory.CreateDirectory(clone.ViseDir);
        Paths.CopyConfig(project, clone);

        if (reviewPrompt is not null)
        {
            File.Copy(reviewPrompt.FullName, Path.Combine(clone.ViseDir, ProjectPrompts.ReviewFile), overwrite: true);
        }

        var cloneVcs = await ProjectSetup.EnsureAsync(clone, cancellationToken);
        SessionFile.Save(clone.SessionDir(zone), new SessionInfo(zone, "review", cloneVcs.Name, clone.Root, baseReference, baseRevision, DateTimeOffset.UtcNow));
        var changes = await vcs.ChangesAsync(baseRevision, workRevision, cancellationToken);
        return await ReviewRun.RunAsync(clone, zone, provider, changes, cancellationToken);
    }

    /// <summary>Where the bench keeps what it reads and writes.</summary>
    internal static class Paths
    {
        public static string RunsRoot(ProjectPaths project) => Path.Combine(project.ViseDir, "cache", "bench");

        public static string EntriesFile(ProjectPaths project) => Path.Combine(project.ViseDir, "bench", "entries.json");

        /// <summary>The project's <c>.vise</c> as it is now (tools, environments, prompts), without its caches and sessions.</summary>
        public static void CopyConfig(ProjectPaths project, ProjectPaths clone)
        {
            foreach (var file in Directory.EnumerateFiles(project.ViseDir, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(project.ViseDir, file).Replace('\\', '/');
                if (relative.StartsWith("cache/", StringComparison.Ordinal) || relative.StartsWith("sessions/", StringComparison.Ordinal))
                {
                    continue;
                }

                var target = Path.Combine(clone.ViseDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }

        // Git marks its object files read-only; a folder of an earlier run goes whole.
        public static void DeleteTree(string path)
        {
            if (!Directory.Exists(path))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(path, recursive: true);
        }
    }
}
