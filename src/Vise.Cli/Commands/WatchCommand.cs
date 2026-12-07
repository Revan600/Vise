using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Vise.Cli.Running;
using Vise.Config.Paths;
using Vise.Events.Runs;
using Vise.Providers.Pool;

namespace Vise.Cli.Commands;

/// <summary>
/// <c>vise watch</c>: the runs of this machine (provider, steps, cost, silence, what each waits for), the seats they hold and
/// the providers cooling down; with a zone, the last events of its runs too.
/// </summary>
internal static class WatchCommand
{
    private const int DetailEvents = 12;
    private static readonly TimeSpan FollowEvery = TimeSpan.FromSeconds(2);

    public static Command Create()
    {
        var zone = new Argument<string?>("zone") { Description = "Show this zone's runs with their last events.", Arity = ArgumentArity.ZeroOrOne };
        var follow = new Option<bool>("--follow") { Description = "Print again every two seconds until stopped." };
        var command = new Command("watch", "Show the runs of this machine, the seats they hold and the providers cooling down.") { zone, follow };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(() => RunAsync(result.GetValue(zone), result.GetValue(follow), cancellationToken)));
        return command;
    }

    private static async Task<int> RunAsync(string? zone, bool follow, CancellationToken cancellationToken)
    {
        do
        {
            Console.Write(Render(zone, DateTimeOffset.UtcNow));
            if (follow)
            {
                try
                {
                    await Task.Delay(FollowEvery, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                Console.WriteLine();
            }
        }
        while (follow);

        return 0;
    }

    internal static string Render(string? zone, DateTimeOffset now)
    {
        var home = UserPaths.FromEnvironment().Home;
        var runs = RunControls.Registry().Live().Where(r => zone is null || r.Zone == zone).ToList();
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"RUNS ({runs.Count})\n");
        foreach (var run in runs)
        {
            var state = State.Of(run.Journals.Count > 0 ? run.Journals[0] : null);
            var silent = state.Last is { } last ? $"{(now - last).TotalSeconds:0} s" : "-";
            text.Append(CultureInfo.InvariantCulture,
                $"  {run.Zone,-24} {state.Provider,-22} step {state.Steps,-4} {state.CostUsd,8:0.0000} USD  silent {silent,-7} {state.Doing}  pid {run.ProcessId}\n");
        }

        var seats = ProviderSeat.Holders(Path.Combine(home, "seats"));
        text.Append(CultureInfo.InvariantCulture, $"SEATS ({seats.Count})\n");
        foreach (var seat in seats.OrderBy(s => s.Provider, StringComparer.Ordinal).ThenBy(s => s.Seat))
        {
            text.Append(CultureInfo.InvariantCulture, $"  {seat.Provider}#{seat.Seat}  pid {seat.ProcessId}  since {seat.Since.ToLocalTime():HH:mm:ss}  {seat.Run}\n");
        }

        var cooling = new ProviderHealth(Path.Combine(home, "health.bin"), TimeProvider.System).Cooling();
        text.Append(CultureInfo.InvariantCulture, $"COOLING ({cooling.Count})\n");
        foreach (var (provider, cooldown) in cooling)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {provider}  until {cooldown.Until.ToLocalTime():yyyy-MM-dd HH:mm}  {cooldown.Reason}\n");
        }

        if (zone is not null)
        {
            foreach (var journal in runs.SelectMany(r => r.Journals))
            {
                text.Append(CultureInfo.InvariantCulture, $"EVENTS {journal}\n");
                foreach (var e in Journals.Tail(journal, DetailEvents))
                {
                    text.Append(CultureInfo.InvariantCulture, $"  {Time(e)} {Describe(e)}\n");
                }
            }
        }

        return text.ToString();
    }

    private static string Time(JsonObject e) =>
        DateTimeOffset.TryParse(e["ts"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "--:--:--";

    private static string Describe(JsonObject e)
    {
        var type = e["type"]?.ToString();
        var detail = type switch
        {
            "tool_call" => e["tool"]?.ToString(),
            "response" => $"step {e["step"]} out {e["outputTokens"]} {e["servedBy"]}",
            "provider_switch" => $"{e["from"]} -> {e["to"]}: {e["reason"]}",
            "context_compact" => $"step {e["step"]}: {e["promptTokens"]} -> about {e["tokensAfter"]} tokens, {e["notesWords"]} words of notes",
            "context_trim" => $"step {e["step"]}: {e["results"]} results, about {e["freedTokens"]} tokens freed",
            "warning" or "note" or "final" => e["text"]?.ToString(),
            "gate" => $"{e["gate"]} {(e["passed"]?.GetValue<bool>() == true ? "passed" : "refused")}",
            "runner_end" => e["status"]?.ToString(),
            _ => null,
        };
        detail = detail?.ReplaceLineEndings(" ");
        return detail is null ? type ?? "?" : $"{type} {(detail.Length > 120 ? detail[..120] + "..." : detail)}";
    }

    /// <summary>What a run's journal says of it so far.</summary>
    private sealed record State(string Provider, int Steps, double CostUsd, DateTimeOffset? Last, string Doing)
    {
        public static State Of(string? journal)
        {
            var (provider, steps, cost, last, doing) = ("?", 0, 0d, (DateTimeOffset?)null, "starting");
            foreach (var e in journal is null ? [] : Journals.All(journal))
            {
                if (DateTimeOffset.TryParse(e["ts"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
                {
                    last = at;
                }

                switch (e["type"]?.ToString())
                {
                    case "session":
                        provider = e["provider"]?.ToString() ?? provider;
                        doing = "waiting for the model";
                        break;
                    case "provider_switch":
                        provider = e["to"]?.ToString() ?? provider;
                        break;
                    case "seat_wait":
                        doing = $"waiting for a seat of {e["provider"]}";
                        break;
                    case "response":
                        steps++;
                        cost += e["costUsd"]?.GetValue<double>() ?? 0;
                        doing = "waiting for the model";
                        break;
                    // The notes request is no step, but the run pays for it.
                    case "context_compact":
                        cost += e["costUsd"]?.GetValue<double>() ?? 0;
                        break;
                    case "tool_call":
                        doing = $"running {e["tool"]}";
                        break;
                    case "final":
                        doing = "in the gates";
                        break;
                    case "runner_end":
                        doing = $"ended {e["status"]}";
                        break;
                }
            }

            return new State(provider, steps, cost, last, doing);
        }
    }
}
