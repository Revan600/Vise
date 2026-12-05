namespace Vise.Workspace;

/// <summary>Every file under a folder, skipping folders by name at any depth.</summary>
public static class DirectoryWalker
{
    public static IEnumerable<string> Files(string directory, IReadOnlyCollection<string> skippedFolders)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
            {
                yield return file;
            }

            foreach (var sub in Directory.EnumerateDirectories(current))
            {
                if (!skippedFolders.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase))
                {
                    pending.Push(sub);
                }
            }
        }
    }
}
