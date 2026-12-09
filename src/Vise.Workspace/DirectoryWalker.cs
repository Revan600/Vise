namespace Vise.Workspace;

/// <summary>Every file under a folder, skipping folders by name at any depth and optional ignored paths; links are not followed.</summary>
public static class DirectoryWalker
{
    public static IEnumerable<string> Files(string directory, IReadOnlyCollection<string> skippedFolders, Func<string, bool>? skipPath = null)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            FileSystemInfo[] entries;
            try
            {
                entries = new DirectoryInfo(current).GetFileSystemInfos();
            }
            catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException or IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                // A link may lead out of the tree or back into it; cloud placeholders are reparse points without a target.
                bool link;
                try
                {
                    link = IsLink(entry);
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (link)
                {
                    continue;
                }

                // Skip hidden names whether directory or file (a git worktree's .git is a file).
                if (skippedFolders.Contains(entry.Name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry is DirectoryInfo)
                {
                    if (skipPath is not null && skipPath(Path.GetRelativePath(directory, entry.FullName).Replace('\\', '/') + "/"))
                    {
                        continue;
                    }

                    pending.Push(entry.FullName);
                }
                else
                {
                    if (skipPath is not null && skipPath(Path.GetRelativePath(directory, entry.FullName).Replace('\\', '/')))
                    {
                        continue;
                    }

                    yield return entry.FullName;
                }
            }
        }
    }

    public static bool IsLink(FileSystemInfo entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null;
}
