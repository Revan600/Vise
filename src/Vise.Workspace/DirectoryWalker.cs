namespace Vise.Workspace;

/// <summary>Every file under a folder, skipping folders by name at any depth; links are not followed.</summary>
public static class DirectoryWalker
{
    public static IEnumerable<string> Files(string directory, IReadOnlyCollection<string> skippedFolders)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
            {
                // A link may lead out of the tree or back into it; cloud placeholders are reparse points without a target.
                if (IsLink(entry))
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    if (!skippedFolders.Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        pending.Push(entry.FullName);
                    }
                }
                else
                {
                    yield return entry.FullName;
                }
            }
        }
    }

    public static bool IsLink(FileSystemInfo entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null;
}
