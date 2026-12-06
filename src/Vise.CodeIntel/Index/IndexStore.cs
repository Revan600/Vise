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
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            var index = IndexFormat.Read(stream);
            if (index is not null)
            {
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
            }

            return index;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException)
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
        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            IndexFormat.Write(stream, index);
        }

        File.Move(temporary, path, overwrite: true);
    }

    // The system drops the lock of a process that died, so a lease never outlives its holder.
    private static FileStream Lease(string path, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException)
            {
                cancellationToken.WaitHandle.WaitOne(LeaseRetry);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private void Prune(string keep)
    {
        var stored = Directory.EnumerateFiles(directory, "*" + Extension).Select(f => new FileInfo(f)).OrderBy(f => f.LastAccessTimeUtc).ToList();
        var total = stored.Sum(f => f.Length);
        foreach (var file in stored)
        {
            if (total <= limitBytes)
            {
                break;
            }

            if (!string.Equals(file.FullName, Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
            {
                total -= file.Length;
                file.Delete();
            }
        }
    }
}
