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

    // Lines a[from..aEnd) against b[from..bEnd), one step per line, in order.
    private static List<(EditKind Kind, int A, int B)> Middle(IReadOnlyList<string> a, IReadOnlyList<string> b, int from, int aEnd, int bEnd)
    {
        int n = aEnd - from, m = bEnd - from, max = n + m, offset = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>();
        var found = false;
        for (var d = 0; d <= max && !found; d++)
        {
            trace.Add((int[])v.Clone());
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
                    found = true;
                    break;
                }
            }
        }

        var steps = new List<(EditKind, int, int)>();
        int cx = n, cy = m;
        for (var d = trace.Count - 1; d >= 0 && (cx > 0 || cy > 0); d--)
        {
            var prev = trace[d];
            var k = cx - cy;
            var down = k == -d || (k != d && prev[offset + k - 1] < prev[offset + k + 1]);
            var pk = down ? k + 1 : k - 1;
            var px = prev[offset + pk];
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
}
