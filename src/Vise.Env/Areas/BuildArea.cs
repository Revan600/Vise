using Vise.Workspace;

namespace Vise.Env.Areas;

/// <summary>
/// A folder the work is applied to for a build. Only one run holds it at a time; before it changes a file it writes the
/// file's original state to a journal, so a run that dies with changes applied is put back by the next one, and readers
/// of the folder keep seeing the originals meanwhile.
/// </summary>
public sealed class BuildArea(IAreaFiles files, IAreaLock areaLock, AppliedChanges journal, ObjectStore objects)
{
    /// <summary>How long a run waiting for a busy area sleeps before it asks again.</summary>
    public static readonly TimeSpan LockRetry = TimeSpan.FromSeconds(2);

    public string Root => files.Root;

    /// <summary>Waits until no other run holds the area; puts back what a dead run left applied.</summary>
    public async Task<IDisposable> AcquireAsync(Action<string> waiting, CancellationToken cancellationToken)
    {
        var announced = false;
        while (true)
        {
            if (TryAcquire() is { } held)
            {
                return held;
            }

            if (!announced)
            {
                waiting($"build area {Root} is busy; waiting in line");
                announced = true;
            }

            await Task.Delay(LockRetry, cancellationToken);
        }
    }

    /// <summary>Holds the area when no other run does, after putting back what a dead run left applied; null when it is busy.</summary>
    public IDisposable? TryAcquire()
    {
        var held = areaLock.TryAcquire();
        if (held is null)
        {
            return null;
        }

        try
        {
            Revert();
        }
        catch
        {
            held.Dispose();
            throw;
        }

        return held;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]?> changes)
    {
        var originals = new List<AppliedChange>();
        foreach (var path in changes.Keys)
        {
            originals.Add(files.Exists(path)
                ? new AppliedChange(path, objects.Put(files.Read(path)), files.IsReadOnly(path))
                : new AppliedChange(path, null, false));
        }

        journal.Write(originals);
        foreach (var (path, content) in changes)
        {
            Writable(path);
            if (content is null)
            {
                Delete(path);
                continue;
            }

            files.Write(path, content);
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
            Writable(entry.Path);
            if (entry.Hash is null)
            {
                Delete(entry.Path);
                continue;
            }

            files.Write(entry.Path, objects.Get(entry.Hash));
            if (entry.ReadOnly)
            {
                files.SetReadOnly(entry.Path, true);
            }
        }

        journal.Clear();
    }

    private void Delete(string path)
    {
        if (files.Exists(path))
        {
            files.Delete(path);
        }
    }

    // Files under version control systems such as Perforce are read-only until opened for edit.
    private void Writable(string path)
    {
        if (files.Exists(path) && files.IsReadOnly(path))
        {
            files.SetReadOnly(path, false);
        }
    }
}
