using System.Text.Json;
using Vise.Abstractions.IO;
using Vise.Contracts.Host;

namespace Vise.Events.Runs;

/// <summary>The projects Vise ran in (<c>~/.vise/projects.json</c>), for readers that show runs of every project.</summary>
public static class KnownProjects
{
    private const int MostKept = 200;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Puts the project first; the file is changed only when it was not first already. A workspace inside another
    /// project's cache (the clone of a branch review) is that project's run, not a project of its own: it is not listed.
    /// Writers take turns on a lock file next to it and replace the list whole, so a reader never waits or sees a part.
    /// </summary>
    public static void Add(string home, string root)
    {
        var path = Path.Combine(home, HostFiles.Projects);
        var full = Path.GetFullPath(root).Replace('\\', '/').TrimEnd('/');
        if (InCache(full))
        {
            return;
        }

        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            try
            {
                Directory.CreateDirectory(home);
                using var turn = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                // A file of a newer Vise is left alone.
                if (ReadFile(path) is not { } projects || (projects.Count > 0 && Same(projects[0], full)))
                {
                    return;
                }

                projects.RemoveAll(p => Same(p, full) || InCache(p));
                projects.Insert(0, full);
                AtomicFile.WriteText(path, JsonSerializer.Serialize(new ProjectsFile(ProjectsFile.CurrentVersion, [.. projects.Take(MostKept)]),
                    HostJsonContext.Default.ProjectsFile));
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Random.Shared.Next(10, 50));
            }
        }
    }

    private static bool InCache(string root) => root.Contains("/.vise/cache/", StringComparison.OrdinalIgnoreCase);

    // One folder under two spellings where the file system does not tell case apart.
    private static bool Same(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static IReadOnlyList<string> Read(string home)
    {
        try
        {
            return ReadFile(Path.Combine(home, HostFiles.Projects)) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // Null for a file of a newer version; a missing or damaged one reads as empty and is written anew.
    private static List<string>? ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0)
            {
                return [];
            }

            var file = JsonSerializer.Deserialize(stream, HostJsonContext.Default.ProjectsFile);
            return file is null ? [] : file.Version > ProjectsFile.CurrentVersion ? null : [.. file.Projects];
        }
        catch (Exception e) when (e is JsonException or FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }
}
