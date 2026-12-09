using Vise.Snapshots.Diff;

namespace Vise.Snapshots.Merge;

/// <summary>A line region where both sides changed the base differently.</summary>
public sealed record MergeConflict(int BaseStart, IReadOnlyList<string> Base, IReadOnlyList<string> Ours, IReadOnlyList<string> Theirs);

/// <param name="Text">The merged text; conflicts are written with git-style markers.</param>
public sealed record MergeResult(string Text, IReadOnlyList<MergeConflict> Conflicts)
{
    public bool IsClean => Conflicts.Count == 0;
}

/// <summary>Line-based three-way merge (diff3): a change on one side is taken; equal changes on both sides are taken once.</summary>
public static class ThreeWayMerge
{
    public static MergeResult Merge(string baseText, string ours, string theirs, string oursLabel = "ours", string theirsLabel = "theirs")
    {
        var b = TextLines.Parse(baseText);
        var o = TextLines.Parse(ours);
        var t = TextLines.Parse(theirs);
        var ourChanges = Changes(b.Lines, o.Lines);
        var theirChanges = Changes(b.Lines, t.Lines);

        var output = new List<string>();
        var conflicts = new List<MergeConflict>();
        var position = 0;
        int i = 0, j = 0;
        while (i < ourChanges.Count || j < theirChanges.Count)
        {
            // The next group: changes of either side whose base ranges touch, merged into one region.
            var start = Math.Min(i < ourChanges.Count ? ourChanges[i].BaseStart : int.MaxValue, j < theirChanges.Count ? theirChanges[j].BaseStart : int.MaxValue);
            var end = start;
            var oursInGroup = new List<Change>();
            var theirsInGroup = new List<Change>();
            bool grew;
            do
            {
                grew = false;
                while (i < ourChanges.Count && Touches(ourChanges[i], start, end, oursInGroup.Count + theirsInGroup.Count == 0))
                {
                    end = Math.Max(end, ourChanges[i].BaseEnd);
                    oursInGroup.Add(ourChanges[i++]);
                    grew = true;
                }

                while (j < theirChanges.Count && Touches(theirChanges[j], start, end, oursInGroup.Count + theirsInGroup.Count == 0))
                {
                    end = Math.Max(end, theirChanges[j].BaseEnd);
                    theirsInGroup.Add(theirChanges[j++]);
                    grew = true;
                }
            }
            while (grew);

            output.AddRange(b.Lines.Skip(position).Take(start - position));
            var baseRegion = b.Lines.Skip(start).Take(end - start).ToList();
            var ourRegion = Apply(b.Lines, start, end, oursInGroup);
            var theirRegion = Apply(b.Lines, start, end, theirsInGroup);
            if (theirsInGroup.Count == 0 || ourRegion.SequenceEqual(theirRegion))
            {
                output.AddRange(ourRegion);
            }
            else if (oursInGroup.Count == 0)
            {
                output.AddRange(theirRegion);
            }
            else
            {
                conflicts.Add(new MergeConflict(start, baseRegion, ourRegion, theirRegion));
                output.Add("<<<<<<< " + oursLabel);
                output.AddRange(ourRegion);
                output.Add("||||||| base");
                output.AddRange(baseRegion);
                output.Add("=======");
                output.AddRange(theirRegion);
                output.Add(">>>>>>> " + theirsLabel);
            }

            position = end;
        }

        output.AddRange(b.Lines.Skip(position));
        var endsWithNewline = ChangedEnding(b, o) ? o.EndsWithNewline : ChangedEnding(b, t) ? t.EndsWithNewline : b.EndsWithNewline;
        return new MergeResult(new TextLines(output, endsWithNewline).Join(), conflicts);
    }

    private sealed record Change(int BaseStart, int BaseEnd, IReadOnlyList<string> Lines);

    private static bool ChangedEnding(TextLines a, TextLines b) => a.EndsWithNewline != b.EndsWithNewline;

    // A change touches the group when its base range overlaps or adjoins it; the first change always starts it.
    private static bool Touches(Change change, int start, int end, bool first) =>
        first ? change.BaseStart == start : change.BaseStart <= end && change.BaseEnd >= start;

    private static List<Change> Changes(IReadOnlyList<string> baseLines, IReadOnlyList<string> side)
    {
        var changes = new List<Change>();
        Change? open = null;
        foreach (var edit in LineDiff.Compute(baseLines, side))
        {
            if (edit.Kind == EditKind.Equal)
            {
                if (open is not null)
                {
                    changes.Add(open);
                    open = null;
                }

                continue;
            }

            var added = edit.Kind == EditKind.Insert ? side.Skip(edit.B).Take(edit.Count).ToList() : [];
            var baseEnd = edit.Kind == EditKind.Delete ? edit.A + edit.Count : edit.A;
            open = open is null
                ? new Change(edit.A, baseEnd, added)
                : open with { BaseEnd = Math.Max(open.BaseEnd, baseEnd), Lines = [.. open.Lines, .. added] };
        }

        if (open is not null)
        {
            changes.Add(open);
        }

        return changes;
    }

    private static List<string> Apply(IReadOnlyList<string> baseLines, int start, int end, List<Change> changes)
    {
        var result = new List<string>();
        var position = start;
        foreach (var change in changes)
        {
            result.AddRange(baseLines.Skip(position).Take(change.BaseStart - position));
            result.AddRange(change.Lines);
            position = change.BaseEnd;
        }

        result.AddRange(baseLines.Skip(position).Take(end - position));
        return result;
    }
}
