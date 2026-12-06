namespace Vise.Snapshots.Diff;

public enum EditKind
{
    Equal,
    Delete,
    Insert,
}

/// <summary>A run of lines: <see cref="A"/> and <see cref="B"/> are where it starts in each text.</summary>
public readonly record struct Edit(EditKind Kind, int A, int B, int Count);

/// <summary>Myers' shortest edit script over lines, after trimming the common prefix and suffix.</summary>
public static class LineDiff
{
    public static IReadOnlyList<Edit> Compute(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var prefix = 0;
        while (prefix < a.Count && prefix < b.Count && a[prefix] == b[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < a.Count - prefix && suffix < b.Count - prefix && a[a.Count - 1 - suffix] == b[b.Count - 1 - suffix])
        {
            suffix++;
        }

        var edits = new List<Edit>();
        Add(edits, EditKind.Equal, 0, 0, prefix);
        foreach (var (kind, i, j) in Middle(a, b, prefix, a.Count - suffix, b.Count - suffix))
        {
            Add(edits, kind, i, j, 1);
        }

        Add(edits, EditKind.Equal, a.Count - suffix, b.Count - suffix, suffix);
        return edits;
    }

    private static void Add(List<Edit> edits, EditKind kind, int a, int b, int count)
    {
        if (count == 0)
        {
            return;
        }

        if (edits.Count > 0 && edits[^1] is var last && last.Kind == kind
            && last.A + (kind == EditKind.Insert ? 0 : last.Count) == a
            && last.B + (kind == EditKind.Delete ? 0 : last.Count) == b)
        {
            edits[^1] = last with { Count = last.Count + count };
            return;
        }

        edits.Add(new Edit(kind, a, b, count));
    }

    /// <summary>
    /// The most edits searched for a shortest script; past it the differing middle is one run of deletions and one of
    /// insertions. Its traces take about <c>MaxEdits</c> squared ints (64 MB here), not the lengths of the texts times it.
    /// </summary>
    public const int MaxEdits = 4_000;

    // Lines a[from..aEnd) against b[from..bEnd), one step per line, in order.
    private static List<(EditKind Kind, int A, int B)> Middle(IReadOnlyList<string> a, IReadOnlyList<string> b, int from, int aEnd, int bEnd)
    {
        int n = aEnd - from, m = bEnd - from;
        var steps = new List<(EditKind, int, int)>();
        if (n == 0 || m == 0 || !Search(a, b, from, n, m, Math.Min(n + m, MaxEdits), out var trace))
        {
            for (var i = 0; i < n; i++)
            {
                steps.Add((EditKind.Delete, from + i, from));
            }

            for (var j = 0; j < m; j++)
            {
                steps.Add((EditKind.Insert, from + n, from + j));
            }

            return steps;
        }

        // trace[d] holds the furthest x on diagonals -d-1..d+1 before step d.
        int Prev(int d, int k) => trace[d][k + d + 1];
        int cx = n, cy = m;
        for (var d = trace.Count - 1; d >= 0 && (cx > 0 || cy > 0); d--)
        {
            var k = cx - cy;
            var down = k == -d || (k != d && Prev(d, k - 1) < Prev(d, k + 1));
            var pk = down ? k + 1 : k - 1;
            var px = Prev(d, pk);
            var py = px - pk;
            while (cx > px && cy > py)
            {
                cx--;
                cy--;
                steps.Add((EditKind.Equal, from + cx, from + cy));
            }

            if (d > 0)
            {
                if (down)
                {
                    cy--;
                    steps.Add((EditKind.Insert, from + cx, from + cy));
                }
                else
                {
                    cx--;
                    steps.Add((EditKind.Delete, from + cx, from + cy));
                }
            }
        }

        steps.Reverse();
        return steps;
    }

    // Myers' forward search; false when the texts differ by more than limit edits.
    private static bool Search(IReadOnlyList<string> a, IReadOnlyList<string> b, int from, int n, int m, int limit, out List<int[]> trace)
    {
        var offset = limit + 1;
        var v = new int[2 * limit + 3];
        trace = [];
        for (var d = 0; d <= limit; d++)
        {
            trace.Add(v[(offset - d - 1)..(offset + d + 2)]);
            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]) ? v[offset + k + 1] : v[offset + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[from + x] == b[from + y])
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;
                if (x >= n && y >= m)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
