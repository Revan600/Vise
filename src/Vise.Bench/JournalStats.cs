using System.Text.RegularExpressions;
using Vise.Events.Runs;

namespace Vise.Bench;

/// <summary>What a run's journal says of it: steps, tool calls, tokens, money, time and how it ended.</summary>
public sealed record JournalStats(
    int Steps,
    IReadOnlyDictionary<string, int> Tools,
    IReadOnlyList<int> CallsPerStep,
    int? FirstEditStep,
    long TokensIn,
    long TokensCache,
    long TokensOut,
    double CostUsd,
    long ModelMs,
    long WallMs,
    string? Status,
    string? Final,
    string? Provider)
{
    private static readonly HashSet<string> Edits = ["edit", "write", "replace_in_files", "delete", "rename", "restore"];

    public int ToolCalls => Tools.Values.Sum();

    public static JournalStats Of(string journal)
    {
        int steps = 0;
        int? firstEdit = null;
        long tokensIn = 0, cache = 0, tokensOut = 0, modelMs = 0, wallMs = 0;
        var cost = 0.0;
        string? status = null, final = null, provider = null;
        var tools = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var perStep = new SortedDictionary<int, int>();
        foreach (var e in Journals.All(journal))
        {
            switch (e["type"]?.ToString())
            {
                case "session":
                    provider = e["provider"]?.ToString();
                    break;
                case "provider_switch":
                    provider = e["to"]?.ToString();
                    break;
                case "response":
                    steps++;
                    tokensIn += Long(e, "inputTokens");
                    cache += Long(e, "cacheReadTokens");
                    tokensOut += Long(e, "outputTokens");
                    modelMs += Long(e, "modelMs");
                    cost += e["costUsd"]?.GetValue<double>() ?? 0;
                    break;
                case "tool_call":
                    var tool = e["tool"]?.ToString() ?? "?";
                    var step = (int)Long(e, "step");
                    tools[tool] = tools.GetValueOrDefault(tool) + 1;
                    perStep[step] = perStep.GetValueOrDefault(step) + 1;
                    firstEdit ??= Edits.Contains(tool) ? step : null;
                    break;
                case "final":
                    final = e["text"]?.ToString();
                    break;
                case "runner_end":
                    status = e["status"]?.ToString();
                    wallMs = Long(e, "wallMs");
                    break;
            }
        }

        // A step without a tool call (the final answer) counts as zero calls.
        var calls = Enumerable.Range(1, steps).Select(s => perStep.GetValueOrDefault(s)).ToList();
        return new JournalStats(steps, tools, calls, firstEdit, tokensIn, cache, tokensOut, cost, modelMs, wallMs, status, final, provider);
    }

    private static long Long(System.Text.Json.Nodes.JsonObject e, string key) => e[key]?.GetValue<long>() ?? 0;

    /// <summary>The run's journal in a session folder: <c>&lt;yyyyMMdd-HHmmss&gt;.jsonl</c>, the latest one.</summary>
    public static string? Latest(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.jsonl").Where(f => Stamped().IsMatch(Path.GetFileName(f))).Order(StringComparer.Ordinal).LastOrDefault()
            : null;

    private static Regex Stamped() => new(@"^\d{8}-\d{6}\.jsonl$", RegexOptions.CultureInvariant);
}
