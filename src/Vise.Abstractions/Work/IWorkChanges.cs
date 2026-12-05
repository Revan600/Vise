namespace Vise.Abstractions.Work;

public sealed record SnapshotSummary(int Id, string Message, IReadOnlyList<string> ChangedFiles);

/// <summary>The agent's work in its working copy, against the base it started from.</summary>
public interface IWorkChanges
{
    /// <param name="path">One file, or null for every changed file.</param>
    string Diff(string? path = null);

    /// <summary>Records the working copy as it is now; throws when nothing changed since the last snapshot.</summary>
    SnapshotSummary Snapshot(string message);

    /// <summary>The work as files to apply to a build area: path to content, or null for a deleted file.</summary>
    IReadOnlyDictionary<string, byte[]?> PendingChanges();
}
