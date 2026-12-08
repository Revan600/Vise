using System.Text;
using Vise.Abstractions.IO;
using Vise.Abstractions.Vcs;
using Vise.Env.Areas;

namespace Vise.Env.Local;

/// <summary>
/// Brings a local build area to the project's base before a build: the files of the workspace's revision with the tracked
/// files the workspace changes, as readers of the workspace see them, so a build tests what the agent reads. Only what can
/// differ is compared - the changes between the revision the area was last brought to and the workspace's, and the locally
/// changed files of both times - so build output and anything else the version control does not track stay as they are.
/// </summary>
/// <param name="files">The area.</param>
/// <param name="workspace">The project's version control.</param>
/// <param name="area">The area's own version control, or null when the area is no checkout.</param>
/// <param name="live">A file of the workspace as readers see it (null: there is none).</param>
/// <param name="statePath">Where the revision the area was brought to is kept.</param>
public sealed class AreaBaseSync(IAreaFiles files, IVcs workspace, Func<IVcs?> area, Func<string, byte[]?> live, string statePath)
{
    private const int ShortRevision = 10;

    private bool toldNoCheckout;

    private sealed record State(string Revision, string AreaHead, IReadOnlyList<string> Local);

    /// <summary>Makes the area's files the base's; the note says what it changed, or why it could not, null when nothing.</summary>
    public async Task<string?> SyncAsync(CancellationToken cancellationToken)
    {
        if (area() is not { } own)
        {
            var first = !toldNoCheckout;
            toldNoCheckout = true;
            return first ? $"build area {files.Root} is not a checkout of the project: it is built as it is, not brought to the base first" : null;
        }

        var revision = await workspace.ResolveAsync("HEAD", cancellationToken);
        var local = await workspace.LocalChangesAsync(cancellationToken);
        var areaHead = await own.ResolveAsync("HEAD", cancellationToken);
        var candidates = new HashSet<string>(local, StringComparer.Ordinal);
        var last = Read();
        var fromLast = last is not null && last.AreaHead == areaHead;
        if (fromLast)
        {
            try
            {
                if (last!.Revision != revision)
                {
                    candidates.UnionWith(await workspace.ChangedPathsAsync(last.Revision, revision, cancellationToken));
                }

                candidates.UnionWith(last.Local);
            }
            catch (VcsException)
            {
                // The revision it was brought to is gone (history rewritten and collected): start over from the area's head.
                fromLast = false;
            }
        }

        if (!fromLast)
        {
            // The first time, or the area's checkout moved since: start from what its own version control says it holds.
            if (areaHead != revision)
            {
                candidates.UnionWith(await workspace.ChangedPathsAsync(areaHead, revision, cancellationToken));
            }

            candidates.UnionWith(await own.LocalChangesAsync(cancellationToken));
        }

        // Deletions first: where the base turned a folder into a file of its name, the folder is gone before the file comes.
        var (written, deleted) = (0, 0);
        var stateDropped = false;
        void BeforeMutation()
        {
            if (!stateDropped)
            {
                // Until the area matches the base, no record says it does: a sync cut short is compared from the area's head next time.
                DropState();
                stateDropped = true;
            }
        }

        var kept = new List<string>();
        foreach (var path in candidates.Where(AreaPath.IsInside).Order(StringComparer.Ordinal))
        {
            if (live(path) is not null)
            {
                kept.Add(path);
            }
            else if (files.Exists(path))
            {
                BeforeMutation();
                Writable(path);
                files.Delete(path);
                RemoveEmptyFolders(Path.GetDirectoryName(path));
                deleted++;
            }
        }

        foreach (var path in kept)
        {
            var wanted = live(path);
            var exists = files.Exists(path);
            if (wanted is null)
            {
                if (exists)
                {
                    BeforeMutation();
                    Writable(path);
                    files.Delete(path);
                    RemoveEmptyFolders(Path.GetDirectoryName(path));
                    deleted++;
                }

                continue;
            }

            if (exists && files.Read(path).AsSpan().SequenceEqual(wanted))
            {
                continue;
            }

            BeforeMutation();
            if (exists)
            {
                Writable(path);
            }

            files.Write(path, wanted);
            written++;
        }

        if (stateDropped || !fromLast || last!.Revision != revision || !last.Local.SequenceEqual(local, StringComparer.Ordinal))
        {
            Write(new State(revision, areaHead, local));
        }

        return written + deleted > 0
            ? $"brought build area {files.Root} to the base {revision[..Math.Min(ShortRevision, revision.Length)]}: {written} written, {deleted} deleted"
            : null;
    }

    /// <summary>
    /// Files a build changed in the area and left so (null: it could not tell which): the next sync compares them with the
    /// base too; when unknown, it starts over from the area's head.
    /// </summary>
    public void Touched(IReadOnlyCollection<string>? paths)
    {
        if (paths is null)
        {
            DropState();
        }
        else if (paths.Count > 0 && Read() is { } state)
        {
            Write(state with { Local = [.. state.Local.Union(paths, StringComparer.Ordinal)] });
        }
    }

    private void DropState()
    {
        if (File.Exists(statePath))
        {
            File.Delete(statePath);
        }
    }

    // The folders a deleted file leaves empty, from the deepest up; a folder holding anything else stays.
    private void RemoveEmptyFolders(string? folder)
    {
        for (; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            var full = Path.Combine(files.Root, folder);
            if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any())
            {
                return;
            }

            Directory.Delete(full);
        }
    }

    private void Writable(string path)
    {
        if (files.IsReadOnly(path))
        {
            files.SetReadOnly(path, false);
        }
    }

    // The revision, the area's own head, then the locally changed files, one a line.
    private State? Read()
    {
        if (!File.Exists(statePath))
        {
            return null;
        }

        var lines = File.ReadAllText(statePath, Encoding.UTF8).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        return lines.Length >= 2 ? new State(lines[0], lines[1], [.. lines.Skip(2).Where(l => l.Length > 0)]) : null;
    }

    private void Write(State state)
    {
        AtomicFile.WriteText(statePath, string.Join('\n', [state.Revision, state.AreaHead, .. state.Local]) + "\n");
    }
}
