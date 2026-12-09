using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Abstractions.IO;
using Vise.Config.Providers;

namespace Vise.Providers.Pool;

/// <summary>
/// OpenRouter's upstream order by what a run costs there. With <c>autoOrder</c> in a provider's <c>routing</c>, the live
/// endpoint prices of the model are read when a run starts (or at most once per <c>refreshHours</c>); endpoints that are
/// up and pass the routing's own filters (ignore, quantizations, max_price, tools, reasoning when the provider thinks) are
/// sorted by
/// <c>profile.cacheRead</c> x cache-read price + <c>profile.input</c> x input price + <c>profile.output</c> x output price
/// (the millions of tokens of a typical run, which only the user knows), and the first <c>take</c> become
/// <c>routing.order</c>. OpenRouter's own price sort weighs input and output only, while most of an agent's prompt is
/// cache reads. With <c>by</c> throughput or latency, the fastest of those within <c>priceSlack</c> of the cheapest run
/// lead, by OpenRouter's median of the last 30 minutes. Without the network the cached order, else the written one, stays.
/// </summary>
public sealed class OpenRouterOrder(HttpClient http, string cacheDir, TimeProvider time, Action<string> note)
{
    private const uint Magic = 0x524F5256; // VROR
    // 2: each upstream with its context window.
    private const byte Version = 2;
    private const double PerMillion = 1_000_000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private const string Cost = "cost";
    private const string Throughput = "throughput";
    private const string Latency = "latency";

    // An upstream's run cost by the profile, its median speed over the last 30 minutes where OpenRouter tells it, and its
    // context window (0 unknown).
    private readonly record struct Ranked(double Run, string Tag, double? Throughput, double? Latency, long Window);

    /// <param name="apiKey">The provider's key: OpenRouter tells the endpoints' speed (throughput, latency) only to a caller with one.</param>
    public async Task<ProviderSettings> ApplyAsync(ProviderSettings settings, CancellationToken cancellationToken, string? apiKey = null)
    {
        if (settings.Routing?["autoOrder"] is not JsonObject auto)
        {
            return settings;
        }

        var routing = settings.Routing.DeepClone().AsObject();
        routing.Remove("autoOrder");
        var profile = auto["profile"] as JsonObject
            ?? throw new Config.ConfigException($"provider '{settings.Name}': routing.autoOrder needs a profile (cacheRead, input, output: millions of tokens of a typical run)");
        // Prices move within hours (an upstream doubled them between two runs three hours apart), so by default every
        // run reads them; the saved order serves when the network does not.
        var refresh = TimeSpan.FromHours(Number(auto["refreshHours"]) ?? 0);
        var take = (int)(Number(auto["take"]) ?? 10);
        var by = auto["by"]?.ToString() ?? Cost;
        if (by is not (Cost or Throughput or Latency))
        {
            throw new Config.ConfigException($"provider '{settings.Name}': routing.autoOrder.by is '{by}'; known: {Cost}, {Throughput}, {Latency}");
        }

        // What price a faster upstream may ask is the user's to say: a fraction over the cheapest run.
        var slack = by == Cost ? 0d : Number(auto["priceSlack"]) is double given && given >= 0 ? given
            : throw new Config.ConfigException($"provider '{settings.Name}': routing.autoOrder.by {by} needs priceSlack, how much more than the cheapest run a faster upstream may cost (0.2: a fifth)");
        // One order per model and what ranks it: another profile, routing or take is another order.
        var inputs = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            settings.Routing.ToJsonString())))[..12];
        var file = Path.Combine(cacheDir, $"openrouter-order-{FileGate.Safe(settings.Model)}-{inputs}.bin");

        var cached = Read(file);
        var order = cached is { } c && time.GetUtcNow() - c.At < refresh ? c.Order : null;
        if (order is null)
        {
            try
            {
                var ranked = Prefer(await RankAsync(settings, routing, profile, apiKey, cancellationToken), by, slack);
                if (ranked.Count > 0)
                {
                    order = [.. ranked.Take(take).Select(r => (r.Tag, r.Window))];
                    Write(file, order);
                    var how = by == Cost ? "" : string.Create(CultureInfo.InvariantCulture, $" by {by} within {slack:0.##} over the cheapest run");
                    note($"openrouter order for {settings.Model}{how}: {string.Join(" > ", ranked.Take(5).Select(r => Describe(r, by)))}");
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException
                                          && !cancellationToken.IsCancellationRequested)
            {
                order = cached?.Order;
                note($"openrouter order for {settings.Model} not refreshed ({e.Message}); using {(order is null ? "the written order" : "the cached order")}");
            }
        }

        if (order is not null)
        {
            routing["order"] = new JsonArray([.. order.Select(t => (JsonNode)t.Tag)]);
        }
        else if (routing["order"] is JsonArray written)
        {
            var ignored = IgnoredSet(routing);
            if (ignored.Count > 0)
            {
                var kept = written.Select(t => t?.ToString())
                    .Where(t => !string.IsNullOrEmpty(t) && !IsIgnored(ignored, t!, null))
                    .Select(t => (JsonNode)t!)
                    .ToArray();
                if (kept.Length > 0)
                {
                    routing["order"] = new JsonArray(kept);
                }
                else
                {
                    routing.Remove("order");
                }
            }
        }

        // Each upstream's window: a run held on one of them has its window, not the smallest of the order.
        var windows = order?.Where(t => t.Window > 0).ToDictionary(t => t.Tag, t => t.Window, StringComparer.OrdinalIgnoreCase);
        return settings with { Routing = routing, UpstreamWindows = windows is { Count: > 0 } ? windows : null };
    }

    private async Task<List<Ranked>> RankAsync(
        ProviderSettings settings, JsonObject routing, JsonObject profile, string? apiKey, CancellationToken cancellationToken)
    {
        var origin = new Uri(settings.Url).GetLeftPart(UriPartial.Authority);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{origin}/api/v1/models/{settings.Model}/endpoints"));
        request.Headers.UserAgent.ParseAdd(ProviderHeaders.UserAgent);
        if (apiKey is { Length: > 0 })
        {
            request.Headers.Authorization = new("Bearer", apiKey);
        }

        using var answer = await http.SendAsync(request, limit.Token);
        var json = await answer.EnsureSuccessStatusCode().Content.ReadAsStringAsync(limit.Token);
        var endpoints = JsonNode.Parse(json)?["data"]?["endpoints"] as JsonArray ?? throw new InvalidOperationException("no endpoints in the answer");
        double Weight(string key) => Number(profile[key]) ?? throw new Config.ConfigException($"provider '{settings.Name}': routing.autoOrder.profile.{key} is missing");
        var (cacheWeight, inputWeight, outputWeight) = (Weight("cacheRead"), Weight("input"), Weight("output"));
        var quantizations = (routing["quantizations"] as JsonArray)?.Select(q => q!.GetValue<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var maxInput = Number(routing["max_price"]?["prompt"]) ?? double.MaxValue;
        var maxOutput = Number(routing["max_price"]?["completion"]) ?? double.MaxValue;
        // OpenRouter's own blacklist: an upstream by its slug ("tenstorrent"), display name ("Slow Host"), or variant ("tenstorrent/fp8").
        var ignored = IgnoredSet(routing);

        var ranked = new List<Ranked>();
        foreach (var endpoint in endpoints.OfType<JsonObject>())
        {
            var tag = endpoint["tag"]?.ToString();
            var providerName = endpoint["provider_name"]?.ToString();
            var supported = (endpoint["supported_parameters"] as JsonArray)?.Select(p => p?.ToString()).ToHashSet() ?? [];
            // OpenRouter marks an upstream that is down or failing below zero (-5 with no uptime in the last 30 minutes).
            if (string.IsNullOrEmpty(tag) || Number(endpoint["status"]) < 0 || IsIgnored(ignored, tag, providerName)
                || (quantizations is not null && !quantizations.Contains(endpoint["quantization"]?.ToString() ?? "unknown"))
                || !supported.Contains("tools") || (ThinkingStyles.Of(settings) != ThinkingStyle.None && !supported.Contains("reasoning")))
            {
                continue;
            }

            var pricing = endpoint["pricing"];
            var (input, output, cacheRead) = (Price(pricing, "prompt"), Price(pricing, "completion"), Price(pricing, "input_cache_read"));
            if (input <= 0 || input > maxInput || output > maxOutput)
            {
                continue;
            }

            // Without a cache price every read costs the full input price.
            ranked.Add(new Ranked(cacheWeight * (cacheRead > 0 ? cacheRead : input) + inputWeight * input + outputWeight * output, tag,
                Number(endpoint["throughput_last_30m"]?["p50"]), Number(endpoint["latency_last_30m"]?["p50"]),
                (long)(Number(endpoint["context_length"]) ?? 0)));
        }

        return [.. ranked.OrderBy(r => r.Run)];
    }

    // The fastest of the upstreams within the slack of the cheapest run, then the rest by price; one whose speed OpenRouter
    // does not tell comes after those whose speed it does.
    private static List<Ranked> Prefer(List<Ranked> byCost, string by, double slack)
    {
        if (by == Cost || byCost.Count == 0)
        {
            return byCost;
        }

        var limit = byCost[0].Run * (1 + slack);
        var within = byCost.Where(r => r.Run <= limit);
        var fastest = by == Throughput
            ? within.OrderBy(r => r.Throughput is null).ThenByDescending(r => r.Throughput ?? 0).ThenBy(r => r.Run)
            : within.OrderBy(r => r.Latency is null).ThenBy(r => r.Latency ?? 0).ThenBy(r => r.Run);
        return [.. fastest, .. byCost.Where(r => r.Run > limit)];
    }

    private static string Describe(Ranked r, string by)
    {
        var price = string.Create(CultureInfo.InvariantCulture, $"{r.Tag} ${r.Run:0.####}{(r.Window > 0 ? $" window {r.Window}" : "")}");
        return by switch
        {
            Throughput => price + (r.Throughput is { } t ? string.Create(CultureInfo.InvariantCulture, $" {t:0} tok/s") : " speed unknown"),
            Latency => price + (r.Latency is { } l ? string.Create(CultureInfo.InvariantCulture, $" {l:0} ms") : " latency unknown"),
            _ => price,
        };
    }

    private static HashSet<string> IgnoredSet(JsonObject routing)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (routing["ignore"] is not JsonArray entries)
        {
            return set;
        }

        foreach (var entry in entries)
        {
            var text = entry?.ToString().Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            set.Add(text);
            set.Add(Slug(text));
        }

        return set;
    }

    private static bool IsIgnored(HashSet<string> ignored, string tag, string? providerName)
    {
        if (ignored.Count == 0)
        {
            return false;
        }

        var prefix = tag.Split('/')[0];
        if (ignored.Contains(tag) || ignored.Contains(prefix) || ignored.Contains(Slug(prefix)))
        {
            return true;
        }

        return providerName is { Length: > 0 } && (ignored.Contains(providerName) || ignored.Contains(Slug(providerName)));
    }

    private static string Slug(string name) => name.Trim().ToLowerInvariant().Replace(' ', '-');

    // A number written either way (10 or 10.0), as JSON from a file or built in code.
    private static double? Number(JsonNode? node) =>
        node is JsonValue value && double.TryParse(value.ToJsonString().Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static double Price(JsonNode? pricing, string key) =>
        double.TryParse(pricing?[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var perToken) ? perToken * PerMillion : 0;

    private static (DateTimeOffset At, List<(string Tag, long Window)> Order)? Read(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            if (reader.ReadUInt32() != Magic || reader.ReadByte() != Version)
            {
                return null;
            }

            var at = DateTimeOffset.FromUnixTimeSeconds(reader.ReadInt64());
            var order = new List<(string Tag, long Window)>();
            for (var count = reader.ReadInt32(); count > 0; count--)
            {
                order.Add((reader.ReadString(), reader.ReadInt64()));
            }

            return (at, order);
        }
        catch (Exception e) when (e is EndOfStreamException or FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Write(string file, List<(string Tag, long Window)> order)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(time.GetUtcNow().ToUnixTimeSeconds());
            writer.Write(order.Count);
            foreach (var (tag, window) in order)
            {
                writer.Write(tag);
                writer.Write(window);
            }
        }

        try
        {
            AtomicFile.Write(file, buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another run wrote the same cache file at the same moment; the computed order is still used.
        }
    }
}
