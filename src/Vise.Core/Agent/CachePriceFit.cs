using Vise.Abstractions.Models;

namespace Vise.Core.Agent;

/// <summary>
/// What a prompt token read from the provider's cache costs against one sent anew, learned from the replies: each reply's
/// tokens and what it cost, fitted by least squares to three prices (new input with cache writes, cache reads, output).
/// A configured price table and a provider's billed cost both come in as the reply's cost.
/// </summary>
public sealed class CachePriceFit
{
    // Three prices need three replies; collinear ones (no cache reads yet) leave them unknown.
    private const int MinReplies = 3;
    private const double Singular = 1e-9;

    // A cache read fitted under a millionth of new input is the round-off of a free one; real discounts run 4-50x.
    private const double Free = 1e-6;

    private readonly double[,] xx = new double[3, 3];
    private readonly double[] xy = new double[3];
    private double? ratio;
    private bool solved;

    /// <summary>The priced replies seen.</summary>
    public int Replies { get; private set; }

    /// <summary>A reply's tokens and its cost; a reply without a cost is left out.</summary>
    public void Add(TokenUsage usage, double? costUsd)
    {
        if (costUsd is not { } cost)
        {
            return;
        }

        // Per million tokens, so the prices come out in USD per million and the sums stay small.
        Span<double> x = [(usage.Input + usage.CacheWrite) / 1e6, usage.CacheRead / 1e6, usage.Output / 1e6];
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                xx[i, j] += x[i] * x[j];
            }

            xy[i] += x[i] * cost;
        }

        Replies++;
        solved = false;
    }

    /// <summary>
    /// How many times a new prompt token costs more than a cached one (50: a cached token costs a fiftieth); null while
    /// unknown, or when the fit gives a cache read that is free or no cheaper than new input.
    /// </summary>
    public double? Ratio
    {
        get
        {
            if (!solved)
            {
                ratio = Solve() is var (miss, cache) && cache > Free * miss && miss > cache ? miss / cache : null;
                solved = true;
            }

            return ratio;
        }
    }

    // Gaussian elimination with partial pivoting on the normal equations.
    private (double Miss, double Cache)? Solve()
    {
        if (Replies < MinReplies)
        {
            return null;
        }

        var a = new double[3, 4];
        var scale = 0d;
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                a[i, j] = xx[i, j];
            }

            a[i, 3] = xy[i];
            scale = Math.Max(scale, Math.Abs(xx[i, i]));
        }

        for (var col = 0; col < 3; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < 3; row++)
            {
                if (Math.Abs(a[row, col]) > Math.Abs(a[pivot, col]))
                {
                    pivot = row;
                }
            }

            if (Math.Abs(a[pivot, col]) <= Singular * scale)
            {
                return null;
            }

            for (var j = 0; j < 4; j++)
            {
                (a[col, j], a[pivot, j]) = (a[pivot, j], a[col, j]);
            }

            for (var row = 0; row < 3; row++)
            {
                if (row == col)
                {
                    continue;
                }

                var factor = a[row, col] / a[col, col];
                for (var j = col; j < 4; j++)
                {
                    a[row, j] -= factor * a[col, j];
                }
            }
        }

        return (a[0, 3] / a[0, 0], a[1, 3] / a[1, 1]);
    }
}
