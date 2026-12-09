using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Vise.CodeIntel.Index;

/// <summary>
/// Tree indexes shared by every run of a project. The key names the set of files (paths and content hashes), the
/// languages and the engine, so a stored index is never stale. One run builds a missing index while the others wait
/// for it; a new set starts from the newest stored index and parses only what differs. The oldest indexes go when the
/// folder outgrows its limit.
/// </summary>
public sealed class IndexStore(string directory, long limitBytes)
{
    private const string Extension = ".idx";
    private static readonly TimeSpan LeaseRetry = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan StaleLease = TimeSpan.FromDays(1);

    public static string KeyOf(IEnumerable<SourceFile> sources, Languages.LanguageCatalog catalog)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"engine {TreeIndex.EngineVersion}\n"));
        foreach (var language in catalog.Languages.OrderBy(l => l.Name, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"{language.Name} {language.Hash}\n"));
        }

        foreach (var source in sources.OrderBy(s => s.Path, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"{source.Path}\0{source.Hash}\n"));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..32];
    }

    public (TreeIndex Index, IndexStats Stats) GetOrBuild(IReadOnlyList<SourceFile> sources, IndexBuilder builder, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        Directory.CreateDirectory(directory);
        var key = KeyOf(sources, builder.Catalog);
        var path = Path.Combine(directory, key + Extension);
        if (Load(path) is { } stored)
        {
            return (stored, new IndexStats("cache", stored.Files.Count, stored.Files.Count, 0, clock.Elapsed, TimeSpan.Zero));
        }

        using var lease = Lease(Path.Combine(directory, key + ".lock"), cancellationToken);
        var waited = clock.Elapsed;
        if (Load(path) is { } builtMeanwhile)
        {
            return (builtMeanwhile, new IndexStats("waited", builtMeanwhile.Files.Count, builtMeanwhile.Files.Count, 0, clock.Elapsed, waited));
        }

        var (index, reused, parsed) = builder.Build(sources, Newest(path));
        Save(path, index);
        Prune(keep: path);
        return (index, new IndexStats("built", index.Files.Count, reused, parsed, clock.Elapsed, waited));
    }

    private static TreeIndex? Load(string path)
    {
        try
        {
            // Delete sharing: another run may prune it meanwhile; this one reads on from what it opened.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            var index = IndexFormat.Read(stream);
            if (index is not null)
            {
                try
                {
                    File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Another run may have pruned or locked the file after we read it: keep the loaded index.
                }
            }

            return index;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private TreeIndex? Newest(string except) =>
        Directory.EnumerateFiles(directory, "*" + Extension)
            .Where(f => !string.Equals(f, except, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(Load)
            .FirstOrDefault(i => i is not null);

    private static void Save(string path, TreeIndex index)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                IndexFormat.Write(stream, index);
            }

            Replace(temporary, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Shared speed cache: if another run or scanner keeps the cache entry locked, keep using the built index in memory.
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    // On Windows a reader or scanner touching the target blocks the move briefly; retry, and accept an index already saved.
    private static void Replace(string temporary, string path)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (true)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(Random.Shared.Next(5, 25));
                    continue;
                }

                // Content-addressed cache: if the same key is already readable on disk, keeping it is equivalent.
                if (Load(path) is not null)
                {
                    return;
                }

                throw;
            }
        }
    }

    // The system drops the lock of a process that died, so a lease never outlives its holder. The file stays: deleted on
    // close, a waiter that opened it before would hold a lock on a name another run makes anew.
    private static FileStream Lease(string path, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                cancellationToken.WaitHandle.WaitOne(LeaseRetry);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private void Prune(string keep)
    {
        var stored = new List<(FileInfo File, long Length, DateTime LastAccess)>();
        foreach (var path in Directory.EnumerateFiles(directory, "*" + Extension))
        {
            try
            {
                var info = new FileInfo(path);
                stored.Add((info, info.Length, info.LastAccessTimeUtc));
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
            {
            }
        }

        stored.Sort((a, b) => a.LastAccess.CompareTo(b.LastAccess));
        var total = stored.Sum(f => f.Length);
        foreach (var (file, length, _) in stored)
        {
            if (total <= limitBytes)
            {
                break;
            }

            if (!string.Equals(file.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    file.Delete();
                    total -= length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Open in a run that cannot share its deletion: the next prune takes it.
                }
            }
        }

        // Leases of indexes long gone, held by nobody.
        foreach (var lease in Directory.EnumerateFiles(directory, "*.lock"))
        {
            if (File.Exists(Path.ChangeExtension(lease, Extension)) || File.GetLastWriteTimeUtc(lease) > DateTime.UtcNow - StaleLease)
            {
                continue;
            }

            try
            {
                using (new FileStream(lease, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1))
                {
                }

                File.Delete(lease);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
