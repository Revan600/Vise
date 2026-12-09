using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;

namespace Vise.Review;

public enum ReviewState
{
    NotRun,
    Green,
    Open,

    /// <summary>The reviewer gave no usable review: the work stays unreviewed.</summary>
    Unusable,
}

/// <summary>Preloaded code context built before a review round starts.</summary>
public sealed record ReviewPreloadResult(
    string Text, IReadOnlyList<ShownLines> Lines, IReadOnlyList<string> OpenedFiles, string? Note = null)
{
    public static ReviewPreloadResult Empty { get; } = new("", [], []);
}

/// <summary>
/// The blind review as a gate before "done" is accepted. The reviewer sees the diff, the existing tests it changed and a
/// pack of facts, never the task or the author's report. Confirmed findings go back to the author; the next round rules on
/// each from the code alone. Findings still open after the last round end the run blocked.
/// </summary>
/// <param name="pack">The pack of facts the reviewer must answer item by item; null gives none.</param>
/// <param name="continueSession">Keep the reviewer's conversation across rounds of one session, sending only the delta diff.</param>
/// <param name="diffBetween">Builds a unified diff between two snapshots of pending changes (required for delta follow-ups).</param>
/// <param name="preload">Optional preloader that injects full changed definitions and pack-cited lines into the round's task.</param>
public sealed class ReviewGate(
    IReviewer reviewer, IWorkChanges work, FactPack? pack, IReadOnlyList<Regex> testFiles, Func<string, int?> fileLines, int rounds,
    string? outOfScope = null, bool continueSession = false,
    Func<IReadOnlyDictionary<string, byte[]?>, IReadOnlyDictionary<string, byte[]?>, string>? diffBetween = null,
    Func<IReadOnlyList<FileDiff>, IReadOnlyList<string>, CancellationToken, Task<ReviewPreloadResult>>? preload = null)
    : IDoneGate
{
    private readonly List<ReviewFinding> open = [];
    private readonly List<string> lines = [];
    private readonly HashSet<string> seenPack = new(StringComparer.Ordinal);
    private Dictionary<string, byte[]?>? previousPending;
    private Dictionary<string, byte[]?>? previousBase;
    private int round;

    public string Name => "review";

    public ReviewState State { get; private set; } = ReviewState.NotRun;

    public double CostUsd { get; private set; }

    /// <summary>The findings open now: after the first round, every finding the reviewer confirmed.</summary>
    public IReadOnlyList<ReviewFinding> Findings => open;

    /// <summary>Items in the pack of facts of the last round.</summary>
    public int Facts { get; private set; }

    /// <summary>The summary lines of the review for the run's report: REVIEW, and OPEN FINDING lines.</summary>
    public IReadOnlyList<string> Lines => State switch
    {
        ReviewState.NotRun => ["REVIEW: not run"],
        ReviewState.Green => [$"REVIEW: green (round {round})", .. lines],
        ReviewState.Unusable => [$"REVIEW: unusable (round {round})", .. lines, .. OpenLines],
        _ => [$"REVIEW: findings open after round {round}", .. OpenLines],
    };

    private IEnumerable<string> OpenLines => open.Select(f => $"OPEN FINDING {f.Id}: {f.Where} - {f.What}");

    public async Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
    {
        round++;
        var diff = work.Diff();
        var files = UnifiedDiffReader.Read(diff);
        var built = pack is null ? Pack.Empty : await pack.BuildAsync(files, cancellationToken);
        var currentPending = continueSession && diffBetween is not null ? ClonePending(work.PendingChanges()) : null;
        var currentBase = currentPending is null ? null : CaptureBase(work, currentPending.Keys);
        // If the overlay rebased onto a newer workspace version between rounds, start a fresh review against the
        // clean rebased diff so changes from other merged zones never appear in the delta.
        var baseMoved = previousBase is not null && currentBase is not null && BaseChanged(work, previousBase, currentBase);
        var followUp = continueSession && round > 1 && previousPending is not null && diffBetween is not null && currentPending is not null && !baseMoved;

        string task;
        IReadOnlyList<string> roundFacts;
        List<string> mustOpen;
        IReadOnlyList<FileDiff> preloadFiles;
        if (followUp)
        {
            var deltaDiff = diffBetween!(previousPending!, currentPending!);
            var deltaFiles = UnifiedDiffReader.Read(deltaDiff);
            roundFacts = built.Items.Where(item => !seenPack.Contains(item)).ToList();
            var changedTestsInDelta = deltaFiles.Where(f => !f.Added && testFiles.Any(g => g.IsMatch(f.Path))).Select(f => f.Path).ToList();
            mustOpen = deltaFiles.Where(f => !f.Deleted && !f.Binary).Select(f => f.Path).ToList();
            preloadFiles = deltaFiles;
            task = ReviewTask.BuildFollowUp(round, deltaDiff, changedTestsInDelta, roundFacts, open, built.Notes);
        }
        else
        {
            roundFacts = built.Items;
            var changedTests = files.Where(f => !f.Added && testFiles.Any(g => g.IsMatch(f.Path))).Select(f => f.Path).ToList();
            // A binary file has no lines to read: the reviewer cannot open it, and is not asked to.
            mustOpen = files.Where(f => !f.Deleted && !f.Binary).Select(f => f.Path).ToList();
            preloadFiles = files;
            task = ReviewTask.Build(diff, changedTests, roundFacts, open, built.Notes, outOfScope);
        }

        Facts = roundFacts.Count;

        var pre = followUp && preload is not null
            ? await preload(preloadFiles, roundFacts, cancellationToken)
            : ReviewPreloadResult.Empty;
        if (pre.Text.Length > 0)
        {
            task += "\n\n" + pre.Text;
        }

        var mustRule = open.Select(f => f.Id).ToList();
        var options = new ReviewRunOptions(Continue: followUp, Shown: pre.Lines, OpenedFiles: pre.OpenedFiles, PreloadNote: pre.Note);
        var reply = await reviewer.ReviewAsync(task, (text, opened) =>
        {
            var problems = ReviewAnswer.Parse(text, mustRule, fileLines, roundFacts.Count).Problems.ToList();
            problems.AddRange(mustOpen.Where(p => !opened.Contains(p)).Select(p => $"you never opened {p}, which the work changes: read it before you judge it"));
            return problems;
        }, options, cancellationToken);
        CostUsd += reply.CostUsd;

        var parsed = ReviewAnswer.Parse(reply.Text, mustRule, fileLines, roundFacts.Count);
        if (reply.Unresolved.Count > 0 || parsed.Verdict.Length == 0)
        {
            // No usable review is no green light: the run ends blocked, findings still open from earlier rounds named.
            State = ReviewState.Unusable;
            lines.AddRange(reply.Unresolved.Take(5).Select(p => "REVIEW PROBLEM: " + p));
            return GateVerdict.Stop(string.Concat(Lines.Select(l => l + "\n")));
        }

        if (currentPending is not null)
        {
            previousPending = currentPending;
            previousBase = currentBase;
        }

        foreach (var item in built.Items)
        {
            seenPack.Add(item);
        }

        var stillOpen = open.Where(f => parsed.Rulings.Any(r => r.Id == f.Id && r.Decision == "OPEN")).ToList();
        open.Clear();
        open.AddRange(stillOpen);
        open.AddRange(parsed.Findings);
        if (open.Count == 0)
        {
            State = ReviewState.Green;
            return GateVerdict.Pass($"the review is green in round {round}");
        }

        State = ReviewState.Open;
        if (round >= rounds)
        {
            return GateVerdict.Stop(string.Concat(Lines.Select(l => l + "\n")));
        }

        var text = new StringBuilder(
            "A reviewer who sees only your diff found these defects. Fix each one. If you are sure a finding is wrong, change nothing "
            + "for it and say why in your report; the reviewer will look at the code again, not at your report. Then report done again.\n\n");
        foreach (var finding in open)
        {
            text.Append(ReviewTask.Describe(finding)).Append('\n');
        }

        return GateVerdict.Refuse(text.ToString());
    }

    private static Dictionary<string, byte[]?> ClonePending(IReadOnlyDictionary<string, byte[]?> pending)
    {
        var copy = new Dictionary<string, byte[]?>(pending.Count, StringComparer.Ordinal);
        foreach (var (path, bytes) in pending)
        {
            copy[path] = bytes is null ? null : (byte[])bytes.Clone();
        }

        return copy;
    }

    private static Dictionary<string, byte[]?> CaptureBase(IWorkChanges work, IEnumerable<string> paths)
    {
        var copy = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var bytes = work.BaseContent(path);
            copy[path] = bytes is null ? null : (byte[])bytes.Clone();
        }

        return copy;
    }

    private static bool BaseChanged(IWorkChanges work, Dictionary<string, byte[]?> before, Dictionary<string, byte[]?> after)
    {
        foreach (var path in before.Keys.Union(after.Keys, StringComparer.Ordinal))
        {
            var b = before.TryGetValue(path, out var prev) ? prev : work.BaseContent(path);
            var a = after.TryGetValue(path, out var curr) ? curr : work.BaseContent(path);
            if (!(b is null && a is null || (b is not null && a is not null && b.AsSpan().SequenceEqual(a))))
            {
                return true;
            }
        }

        return false;
    }
}
