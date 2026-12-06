namespace Vise.Env.Areas;

/// <summary>Paths of files in a build area, as the work names them: relative to the area, never out of it.</summary>
internal static class AreaPath
{
    public static string Checked(string path) =>
        IsInside(path) ? path : throw new ArgumentException($"'{path}' is no path inside the build area");

    public static bool IsInside(string path) =>
        path.Length > 0 && !Path.IsPathRooted(path) && !path.Contains(':', StringComparison.Ordinal)
        && path.Split('/', '\\').All(part => part is not ("" or "." or ".."));

    /// <summary>A name a remote listing gives is one name, never a path of its own.</summary>
    public static bool IsPlainName(string name) =>
        name is not ("" or "." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0;
}
