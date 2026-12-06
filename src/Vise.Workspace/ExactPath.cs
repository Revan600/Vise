namespace Vise.Workspace;

/// <summary>
/// Paths spelled as the version control spells them: where the file system ignores case (Windows, macOS), "Foo.cs" is still
/// not "foo.cs", so a case-only rename is a rename and one file is never listed under two names.
/// </summary>
public static class ExactPath
{
    public static bool IgnoresCase { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>The file exists under <paramref name="root"/> with every part of its path spelled as given.</summary>
    public static bool FileExists(string root, string full) => File.Exists(full) && Spelled(root, full);

    /// <summary>Each part of <paramref name="full"/> below <paramref name="root"/> is spelled as on disk; true where case matters anyway.</summary>
    public static bool Spelled(string root, string full)
    {
        if (!IgnoresCase)
        {
            return true;
        }

        var folder = root;
        foreach (var part in Path.GetRelativePath(root, full).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Directory.EnumerateFileSystemEntries(folder, part).Any(e => string.Equals(Path.GetFileName(e), part, StringComparison.Ordinal)))
            {
                return false;
            }

            folder = Path.Combine(folder, part);
        }

        return true;
    }
}
