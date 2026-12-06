using System.Globalization;
using System.Text;

namespace Vise.Bench.Ab;

/// <summary>A run of an A/B as its journal tells it.</summary>
public sealed record AbRun(string Zone, string Arm, JournalStats Stats);

/// <summary>The numbers of an A/B: one row a run, then the arms side by side.</summary>
public static class AbReport
{
    private static readonly string[] Reading = ["read", "grep", "edit"];

    public static string Table(IReadOnlyList<AbRun> runs)
    {
        var text = new StringBuilder();
        text.Append("| run | status | steps | calls/step | 1-call steps | read+grep+edit | first edit at step | run_tests | cost $ | model min |\n");
        text.Append("|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (var run in runs.OrderBy(r => r.Zone, StringComparer.Ordinal))
        {
            var s = run.Stats;
            var single = s.Steps == 0 ? 0 : 100.0 * s.CallsPerStep.Count(c => c == 1) / s.Steps;
            text.Append(CultureInfo.InvariantCulture,
                $"| {run.Zone} | {s.Status ?? "running"} | {s.Steps} | {(double)s.ToolCalls / Math.Max(1, s.Steps):0.00} | {single:0}% | "
                + $"{Reading.Sum(t => s.Tools.GetValueOrDefault(t))} | {(s.FirstEditStep?.ToString(CultureInfo.InvariantCulture) ?? "-")} | "
                + $"{s.Tools.GetValueOrDefault("run_tests")} | {s.CostUsd:0.0000} | {s.ModelMs / 60000.0:0.0} |\n");
        }

        text.Append("\n| arm | runs | ok | steps, mean | cost $, mean | model min, mean |\n|---|---|---|---|---|---|\n");
        foreach (var arm in runs.GroupBy(r => r.Arm).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture,
                $"| {arm.Key} | {arm.Count()} | {arm.Count(r => r.Stats.Status == "ok")} | {arm.Average(r => r.Stats.Steps):0.0} | "
                + $"{arm.Average(r => r.Stats.CostUsd):0.0000} | {arm.Average(r => r.Stats.ModelMs) / 60000.0:0.0} |\n");
        }

        return text.ToString();
    }
}
