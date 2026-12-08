namespace Vise.Providers.Pool;

/// <summary>A small file shared by the runs of this machine: opened by one process at a time, the open stream is the lock.</summary>
internal static class FileGate
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AccessPatience = TimeSpan.FromSeconds(2);

    public static FileStream Open(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var now = DateTime.UtcNow;
        var deadline = now + Patience;
        var accessDeadline = now + AccessPatience;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Random.Shared.Next(5, 30));
            }
            catch (UnauthorizedAccessException) when (DateTime.UtcNow < accessDeadline)
            {
                Thread.Sleep(Random.Shared.Next(5, 30));
            }
        }
    }

    /// <summary>A file name made of a provider's name, whatever characters it holds.</summary>
    public static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_'));
}
