using System.Globalization;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Contracts.Host;

namespace Vise.Providers.Pool;

/// <summary>
/// A provider's published limits (<c>rpm</c>, <c>tpm</c>, <c>rpd</c>), kept by every run of this machine together in a
/// ledger (<c>~/.vise/rate/&lt;provider&gt;.bin</c>) of the last minute's requests and the day's count. Before a request
/// the run waits until the minute has room; when the wait would be long, or the day is spent, it gives the provider up,
/// so the pool can move the run elsewhere.
/// </summary>
public sealed class RateLimiter(string file, ProviderSettings provider, TimeProvider time, Func<TimeSpan, CancellationToken, Task> delay, Action<string> warn)
{
    /// <summary>The longest wait to stay under a limit; beyond it the provider counts as unavailable now.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(90);

    private const uint Magic = HostFiles.RateMagic;
    private const byte Version = HostFiles.RateVersion;
    private const long Minute = 60_000;
    private static readonly TimeSpan Margin = TimeSpan.FromMilliseconds(200);

    public bool Active => provider.Rpm > 0 || provider.Tpm > 0 || provider.Rpd > 0;

    /// <summary>Room for a request of about <paramref name="tokens"/> input tokens; returns the reservation to settle.</summary>
    public async Task<long> ReserveAsync(long tokens, CancellationToken cancellationToken)
    {
        if (!Active)
        {
            return 0;
        }

        var waited = TimeSpan.Zero;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan need;
            using (var stream = FileGate.Open(file))
            {
                var ledger = Ledger.Read(stream);
                var now = time.GetUtcNow();
                var at = now.ToUnixTimeMilliseconds();
                ledger.Entries.RemoveAll(e => e.At <= at - Minute);
                var today = int.Parse(now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                if (ledger.Day != today)
                {
                    ledger.Day = today;
                    ledger.DayCount = 0;
                }

                if (provider.Rpd > 0 && ledger.DayCount >= provider.Rpd)
                {
                    throw new ProviderException($"{provider.Name}: the day's {provider.Rpd} requests are spent (rpd)", ProviderFailure.DayLimit);
                }

                need = Need(ledger.Entries, tokens, at);
                if (need <= TimeSpan.Zero)
                {
                    var id = at * 1000 + Random.Shared.Next(1000);
                    ledger.Entries.Add(new Entry(id, at, tokens));
                    ledger.DayCount++;
                    ledger.Write(stream);
                    return id;
                }
            }

            if (waited + need > MaxWait)
            {
                throw new ProviderException(
                    $"{provider.Name}: its limits (rpm {provider.Rpm}, tpm {provider.Tpm}) would hold this request {(waited + need).TotalSeconds:0} s");
            }

            need += Margin;
            warn($"pacing {provider.Name}: waiting {need.TotalSeconds:0.0} s to stay under its limits (rpm {provider.Rpm}, tpm {provider.Tpm})");
            await delay(need, cancellationToken);
            waited += need;
        }
    }

    /// <summary>Replaces a reservation's estimate with the tokens the provider counted.</summary>
    public void Settle(long id, long tokens)
    {
        if (!Active || id == 0)
        {
            return;
        }

        using var stream = FileGate.Open(file);
        var ledger = Ledger.Read(stream);
        var index = ledger.Entries.FindIndex(e => e.Id == id);
        if (index >= 0)
        {
            ledger.Entries[index] = ledger.Entries[index] with { Tokens = tokens };
            ledger.Write(stream);
        }
    }

    // How long until the minute has room for one more request of this size.
    private TimeSpan Need(List<Entry> entries, long tokens, long at)
    {
        var need = 0L;
        if (provider.Rpm > 0 && entries.Count >= provider.Rpm)
        {
            need = entries.Min(e => e.At) + Minute - at;
        }

        // A single request over the whole limit is sent anyway: the server judges it.
        var used = entries.Sum(e => e.Tokens);
        if (provider.Tpm > 0 && tokens <= provider.Tpm && used + tokens > provider.Tpm)
        {
            var excess = used + tokens - provider.Tpm;
            foreach (var entry in entries.OrderBy(e => e.At))
            {
                excess -= entry.Tokens;
                if (excess <= 0)
                {
                    need = Math.Max(need, entry.At + Minute - at);
                    break;
                }
            }
        }

        return TimeSpan.FromMilliseconds(need);
    }

    private readonly record struct Entry(long Id, long At, long Tokens);

    private sealed class Ledger
    {
        public int Day { get; set; }

        public int DayCount { get; set; }

        public List<Entry> Entries { get; } = [];

        // A damaged ledger reads as empty: the limit is kept again from the next request.
        public static Ledger Read(FileStream stream)
        {
            var ledger = new Ledger();
            if (stream.Length == 0)
            {
                return ledger;
            }

            stream.Position = 0;
            try
            {
                using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
                if (reader.ReadUInt32() == Magic && reader.ReadByte() == Version)
                {
                    ledger.Day = reader.ReadInt32();
                    ledger.DayCount = reader.ReadInt32();
                    var count = reader.ReadInt32();
                    for (var i = 0; i < count; i++)
                    {
                        ledger.Entries.Add(new Entry(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64()));
                    }
                }
            }
            catch (EndOfStreamException)
            {
                return new Ledger();
            }

            return ledger;
        }

        public void Write(FileStream stream)
        {
            stream.Position = 0;
            stream.SetLength(0);
            using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(Day);
            writer.Write(DayCount);
            writer.Write(Entries.Count);
            foreach (var entry in Entries)
            {
                writer.Write(entry.Id);
                writer.Write(entry.At);
                writer.Write(entry.Tokens);
            }
        }
    }
}
