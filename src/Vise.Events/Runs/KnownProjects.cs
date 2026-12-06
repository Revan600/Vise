using System.Text.Json;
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
                using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                // A file of a newer Vise is left alone.
                if (Read(stream) is not { } projects || (projects.Count > 0 && projects[0] == full))
                {
                    return;
                }

                projects.RemoveAll(p => p == full || InCache(p));
                projects.Insert(0, full);
                stream.SetLength(0);
                JsonSerializer.Serialize(stream, new ProjectsFile(ProjectsFile.CurrentVersion, [.. projects.Take(MostKept)]), HostJsonContext.Default.ProjectsFile);
                return;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Random.Shared.Next(10, 50));
            }
        }
    }

    private static bool InCache(string root) => root.Contains("/.vise/cache/", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Read(string home)
    {
        var path = Path.Combine(home, HostFiles.Projects);
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Read(stream) ?? [];
    }

    // Null for a file of a newer version; a damaged one reads as empty and is written anew.
    private static List<string>? Read(FileStream stream)
    {
        if (stream.Length == 0)
        {
            return [];
        }

        try
        {
            var file = JsonSerializer.Deserialize(stream, HostJsonContext.Default.ProjectsFile);
            stream.Position = 0;
            return file is null ? [] : file.Version > ProjectsFile.CurrentVersion ? null : [.. file.Projects];
        }
        catch (JsonException)
        {
            stream.Position = 0;
            return [];
        }
    }
}
