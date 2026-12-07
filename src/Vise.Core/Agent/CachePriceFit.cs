using Vise.Abstractions.Models;

namespace Vise.Core.Agent;

/// <summary>
/// What a prompt token read from the provider's cache costs against one sent anew, learned from the replies: each reply's
/// tokens and what it cost, fitted by least squares to a price per kind of token (new input, cache reads, cache writes,
/// output). A configured price table and a provider's billed cost both come in as the reply's cost.
/// </summary>
public sealed class CachePriceFit
{
    private const int NewInput = 0;
    private const int Read = 1;
    private const int Write = 2;
    private const int Kinds = 4;
    private const double Singular = 1e-9;

    // A cache read fitted under a millionth of new input is the round-off of a free one; real discounts run 4-50x.
    private const double Free = 1e-6;

    private readonly double[,] xx = new double[Kinds, Kinds];
    private readonly double[] xy = new double[Kinds];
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
        Span<double> x = [usage.Input / 1e6, usage.CacheRead / 1e6, usage.CacheWrite / 1e6, usage.Output / 1e6];
        for (var i = 0; i < Kinds; i++)
        {
            for (var j = 0; j < Kinds; j++)
            {
                xx[i, j] += x[i] * x[j];
            }

            xy[i] += x[i] * cost;
        }

        Replies++;
        solved = false;
    }

    /// <summary>
    /// How many times a prompt token sent anew costs more than a cached one (50: a cached token costs a fiftieth); null
    /// while unknown, or when the fit gives a cache read that is free or no cheaper. Sent anew means written to the cache
    /// where the provider bills cache writes (the prompt after a change is written again), new input elsewhere.
    /// </summary>
    public double? Ratio
    {
        get
        {
            if (!solved)
            {
                ratio = null;
                if (Solve() is { } prices)
                {
                    var anew = xx[Write, Write] > 0 ? prices[Write] : prices[NewInput];
                    var cache = prices[Read];
                    ratio = cache > Free * anew && anew > cache ? anew / cache : null;
                }

                solved = true;
            }

            return ratio;
        }
    }

    // The price of each kind of token the replies had (0 for a kind none had), by Gaussian elimination with partial
    // pivoting on the normal equations. Null while there are fewer replies than prices, when the replies cannot tell the
    // prices apart (no cache reads yet), or when a price comes out free or negative: the costs follow no one price list.
    private double[]? Solve()
    {
        Span<int> kinds = stackalloc int[Kinds];
        var n = 0;
        for (var i = 0; i < Kinds; i++)
        {
            if (xx[i, i] > 0)
            {
                kinds[n++] = i;
            }
        }

        if (n == 0 || Replies < n)
        {
            return null;
        }

        var a = new double[n, n + 1];
        var scale = 0d;
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                a[i, j] = xx[kinds[i], kinds[j]];
            }

            a[i, n] = xy[kinds[i]];
            scale = Math.Max(scale, a[i, i]);
        }

        for (var col = 0; col < n; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < n; row++)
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

            for (var j = 0; j <= n; j++)
            {
                (a[col, j], a[pivot, j]) = (a[pivot, j], a[col, j]);
            }

            for (var row = 0; row < n; row++)
            {
                if (row == col)
                {
                    continue;
                }

                var factor = a[row, col] / a[col, col];
                for (var j = col; j <= n; j++)
                {
                    a[row, j] -= factor * a[col, j];
                }
            }
        }

        var prices = new double[Kinds];
        for (var i = 0; i < n; i++)
        {
            var price = a[i, n] / a[i, i];
            if (!(price > 0))
            {
                return null;
            }

            prices[kinds[i]] = price;
        }

        return prices;
    }
}
