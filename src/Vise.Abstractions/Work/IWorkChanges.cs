namespace Vise.Abstractions.Work;

public sealed record SnapshotSummary(int Id, string Message, IReadOnlyList<string> ChangedFiles);

/// <param name="Changes">Path to content, or null for a deleted file.</param>
/// <param name="Conflicts">Paths where the work and the latest base changed the same lines differently, or still hold unresolved conflicts.</param>
/// <param name="Merged">Paths cleanly rebased onto the workspace's latest version during this merge.</param>
public sealed record MergedWork(
    IReadOnlyDictionary<string, byte[]?> Changes,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string>? Merged = null)
{
    public IReadOnlyList<string> Rebased => Merged ?? [];
}

/// <summary>The agent's work in its working copy, against the base it started from.</summary>
public interface IWorkChanges
{
    /// <param name="path">One file, or null for every changed file.</param>
    string Diff(string? path = null);

    /// <summary>Records the working copy as it is now; throws when nothing changed since the last snapshot.</summary>
    SnapshotSummary Snapshot(string message);

    /// <summary>The work as files to apply to a build area: path to content, or null for a deleted file.</summary>
    IReadOnlyDictionary<string, byte[]?> PendingChanges();

    /// <summary>The content a changed path had in the base the work started from; null when it did not exist.</summary>
    byte[]? BaseContent(string path);

    /// <summary>Merges drifted files onto the workspace as it is now and advances their recorded base.</summary>
    MergedWork MergeOntoLatestBase();

    /// <summary>Async variant that also runs host sync hooks (such as advancing the session's base revision).</summary>
    Task<MergedWork> MergeOntoLatestBaseAsync(CancellationToken cancellationToken) =>
        Task.FromResult(MergeOntoLatestBase());

    /// <summary>Drops the work's change to a path, which reads from the workspace again; false when the work never touched it.</summary>
    bool Restore(string path);

    /// <summary>The path back to the last snapshot of the work (the base when there is none); false when it already is so.</summary>
    bool RestoreToSnapshot(string path);

    /// <summary>Takes files something else wrote (a build's code generator) into the work: path to content, or null to delete.</summary>
    void Adopt(IReadOnlyDictionary<string, byte[]?> files);
}
