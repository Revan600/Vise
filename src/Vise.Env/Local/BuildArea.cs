using Vise.Workspace;

namespace Vise.Env.Local;

/// <summary>
/// A folder the work is applied to for a build. Only one run holds it at a time; before it changes a file it writes the
/// file's original state to a journal, so a run that dies with changes applied is put back by the next one, and readers
/// of the folder keep seeing the originals meanwhile.
/// </summary>
public sealed class BuildArea(string root, string lockPath, AppliedChanges journal, ObjectStore objects)
{
    private static readonly TimeSpan LockRetry = TimeSpan.FromSeconds(2);

    public string Root { get; } = Path.GetFullPath(root);

    /// <summary>Waits until no other run holds the area; puts back what a dead run left applied.</summary>
    public async Task<IDisposable> AcquireAsync(Action<string> waiting, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        var announced = false;
        while (true)
        {
            try
            {
                var handle = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                Revert();
                return handle;
            }
            catch (IOException) when (!cancellationToken.IsCancellationRequested)
            {
                if (!announced)
                {
                    waiting($"build area {Root} is busy; waiting in line");
                    announced = true;
                }

                await Task.Delay(LockRetry, cancellationToken);
            }
        }
    }

    public void Apply(IReadOnlyDictionary<string, byte[]?> changes)
    {
        var originals = new List<AppliedChange>();
        foreach (var path in changes.Keys)
        {
            var full = Full(path);
            originals.Add(File.Exists(full)
                ? new AppliedChange(path, objects.Put(File.ReadAllBytes(full)), File.GetAttributes(full).HasFlag(FileAttributes.ReadOnly))
                : new AppliedChange(path, null, false));
        }

        journal.Write(originals);
        foreach (var (path, content) in changes)
        {
            var full = Full(path);
            Writable(full);
            if (content is null)
            {
                File.Delete(full);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, content);
        }
    }

    /// <summary>Puts every file the journal names back as it was, read-only flag included.</summary>
    public void Revert()
    {
        if (!journal.Active)
        {
            return;
        }

        foreach (var entry in journal.Read())
        {
            var full = Full(entry.Path);
            Writable(full);
            if (entry.Hash is null)
            {
                File.Delete(full);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, objects.Get(entry.Hash));
            if (entry.ReadOnly)
            {
                File.SetAttributes(full, File.GetAttributes(full) | FileAttributes.ReadOnly);
            }
        }

        journal.Clear();
    }

    private string Full(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    // Files under version control systems such as Perforce are read-only until opened for edit.
    private static void Writable(string full)
    {
        if (File.Exists(full) && File.GetAttributes(full).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(full, File.GetAttributes(full) & ~FileAttributes.ReadOnly);
        }
    }
}
