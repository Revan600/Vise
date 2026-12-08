namespace Vise.Abstractions.Work;

/// <summary>
/// Workspace-relative mount paths for read-only reference trees (for example <c>third_party/blink</c>).
/// </summary>
public static class TreeMount
{
    private static readonly HashSet<string> ReservedSegments = new(
        [".git", ".vise", ".svn", "bin", "obj", "node_modules"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Normalizes a configured mount point to forward slashes without trailing slashes.
    /// Returns false with an explanation when the path escapes the workspace or targets a hidden folder.
    /// </summary>
    public static bool TryNormalize(string raw, out string mount, out string? error)
    {
        mount = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "mount path cannot be empty";
            return false;
        }

        var slashed = raw.Replace('\\', '/');
        if (slashed.StartsWith('/') || Path.IsPathRooted(raw) || slashed.Contains(':', StringComparison.Ordinal))
        {
            error = "mount path must be relative to the workspace root";
            return false;
        }

        var trimmed = slashed.TrimEnd('/');
        if (trimmed.Length == 0)
        {
            error = "mount path cannot be the workspace root itself";
            return false;
        }

        var parts = trimmed.Split('/');
        foreach (var part in parts)
        {
            if (part.Length == 0 || part is "." or "..")
            {
                error = "mount path cannot contain empty, '.' or '..' segments";
                return false;
            }

            if (part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl))
            {
                error = "a mount path segment may not end with a dot or space, or hold control characters";
                return false;
            }

            if (ReservedSegments.Contains(part))
            {
                error = $"mount path cannot go through hidden folder '{part}'";
                return false;
            }
        }

        mount = string.Join('/', parts);
        error = null;
        return true;
    }

    /// <summary>True when <paramref name="path"/> is the mount itself or a path inside it.</summary>
    public static bool IsUnder(string path, string mount)
    {
        var clean = path.TrimEnd('/');
        return clean == mount
            || (clean.Length > mount.Length && clean[mount.Length] == '/' && clean.StartsWith(mount, StringComparison.Ordinal));
    }

    /// <summary>True when two normalized mount points are the same folder or one sits inside the other.</summary>
    public static bool Overlaps(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase)
        || (first.Length > second.Length && first[second.Length] == '/' && first.StartsWith(second, StringComparison.OrdinalIgnoreCase))
        || (second.Length > first.Length && second[first.Length] == '/' && second.StartsWith(first, StringComparison.OrdinalIgnoreCase));
}
