using System.Text;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Contracts.Host;

namespace Vise.Providers.Pool;

public sealed record Cooldown(DateTimeOffset Until, string Reason);

/// <summary>
/// Providers cooling down after a failure, shared by every run of this machine (<c>~/.vise/health.bin</c>): a run that
/// gave a provider up keeps the next runs from starting on it.
/// </summary>
public sealed class ProviderHealth(string file, TimeProvider time)
{
    private const uint Magic = HostFiles.HealthMagic;
    private const byte Version = HostFiles.HealthVersion;
    private const int MaxReason = 300;

    /// <summary>The providers cooling down now.</summary>
    public IReadOnlyDictionary<string, Cooldown> Cooling()
    {
        using var stream = FileGate.Open(file);
        return Read(stream);
    }

    /// <summary>How long a provider rests after a failure of this kind.</summary>
    public static DateTimeOffset Until(ProviderFailure failure, PoolSettings pool, DateTimeOffset now) => failure switch
    {
        // The day's requests come back at the next UTC day.
        ProviderFailure.DayLimit => new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero).AddMinutes(1),
        ProviderFailure.Account => now.AddMinutes(pool.AccountCooldownMinutes),
        _ => now.AddMinutes(pool.CooldownMinutes),
    };

    public void Cool(string provider, DateTimeOffset until, string reason)
    {
        using var stream = FileGate.Open(file);
        var entries = Read(stream).ToDictionary(StringComparer.OrdinalIgnoreCase);
        entries[provider] = new Cooldown(until, reason.Length > MaxReason ? reason[..MaxReason] : reason);
        stream.SetLength(0);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(entries.Count);
        foreach (var (name, cooldown) in entries)
        {
            writer.Write(name);
            writer.Write(cooldown.Until.ToUnixTimeSeconds());
            writer.Write(cooldown.Reason);
        }
    }

    // Expired entries are left out; a damaged file reads as no cool-downs.
    private Dictionary<string, Cooldown> Read(FileStream stream)
    {
        var entries = new Dictionary<string, Cooldown>(StringComparer.OrdinalIgnoreCase);
        if (stream.Length == 0)
        {
            return entries;
        }

        var now = time.GetUtcNow();
        try
        {
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadUInt32() != Magic || reader.ReadByte() != Version)
            {
                return entries;
            }

            var count = reader.ReadInt32();
            for (var i = 0; i < count; i++)
            {
                var name = reader.ReadString();
                var until = DateTimeOffset.FromUnixTimeSeconds(reader.ReadInt64());
                var reason = reader.ReadString();
                if (until > now)
                {
                    entries[name] = new Cooldown(until, reason);
                }
            }
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or ArgumentOutOfRangeException or DecoderFallbackException)
        {
            entries.Clear();
        }
        finally
        {
            stream.Position = 0;
        }

        return entries;
    }
}
