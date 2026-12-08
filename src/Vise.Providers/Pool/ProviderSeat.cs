using System.Diagnostics;
using System.Globalization;
using Vise.Abstractions.IO;
using Vise.Config.Providers;
using Vise.Contracts.Host;

namespace Vise.Providers.Pool;

/// <summary>A run that holds a seat: its process, since when and what it is.</summary>
public sealed record SeatHolder(string Provider, int Seat, int ProcessId, DateTimeOffset Since, string Run);

/// <summary>
/// One of a provider's <c>maxConcurrent</c> seats on this machine: a lock file in <c>~/.vise/seats</c> held open without
/// sharing. The system closes it when the holder exits or dies, so a crashed run never keeps a seat. A holder file next
/// to it says who sits there.
/// </summary>
public sealed class ProviderSeat : IDisposable
{
    private readonly FileStream? lockStream;
    private readonly string? holderFile;
    private bool disposed;

    private ProviderSeat(FileStream? lockStream, string? holderFile, string provider, int index)
    {
        this.lockStream = lockStream;
        this.holderFile = holderFile;
        Provider = provider;
        Index = index;
    }

    public string Provider { get; }

    /// <summary>The seat's number, or -1 for a provider without a limit.</summary>
    public int Index { get; }

    /// <summary>A free seat, or null when all are taken. A provider without <c>maxConcurrent</c> always has one.</summary>
    public static ProviderSeat? TryTake(string seatsDir, ProviderSettings provider, string run)
    {
        if (provider.MaxConcurrent <= 0)
        {
            return new ProviderSeat(null, null, provider.Name, -1);
        }

        Directory.CreateDirectory(seatsDir);
        for (var i = 0; i < provider.MaxConcurrent; i++)
        {
            var path = Path.Combine(seatsDir, $"{FileGate.Safe(provider.Name)}-{i}.lock");
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var holder = Path.ChangeExtension(path, ".holder");
            try
            {
                AtomicFile.WriteText(holder, string.Create(CultureInfo.InvariantCulture,
                    $"{HostFiles.SeatHeader}\n{Environment.ProcessId}\n{DateTimeOffset.UtcNow:O}\n{provider.Name}\n{run}\n"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Someone reads the holder file this moment: the seat is ours, only its note waits for the next taker.
            }

            return new ProviderSeat(stream, holder, provider.Name, i);
        }

        return null;
    }

    /// <summary>The seats held now by live processes.</summary>
    public static IReadOnlyList<SeatHolder> Holders(string seatsDir)
    {
        if (!Directory.Exists(seatsDir))
        {
            return [];
        }

        var holders = new List<SeatHolder>();
        foreach (var file in Directory.EnumerateFiles(seatsDir, "*.holder"))
        {
            string[] lines;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var list = new List<string>();
                while (reader.ReadLine() is { } line)
                {
                    list.Add(line);
                }

                lines = [.. list];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(file);
            if (lines.Length >= 5 && lines[0] == HostFiles.SeatHeader && int.TryParse(lines[1], CultureInfo.InvariantCulture, out var pid) && Alive(pid)
                && DateTimeOffset.TryParse(lines[2], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var since)
                && int.TryParse(name[(name.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture, out var seat))
            {
                holders.Add(new SeatHolder(lines[3], seat, pid, since, lines[4]));
            }
        }

        return holders;
    }

    public void Dispose()
    {
        // A second call would delete the holder file of whoever took the seat since.
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (holderFile is not null)
        {
            try
            {
                File.Delete(holderFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The next holder overwrites it.
            }
        }

        lockStream?.Dispose();
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // A process this user may not look into exists: it holds the seat.
            return true;
        }
    }
}
