namespace Vise.Abstractions.Vcs;

/// <param name="Changes">Path to new content, or null for a deleted file.</param>
public sealed record PublishedCommit(string Message, IReadOnlyDictionary<string, byte[]?> Changes);

/// <summary>The version control system of a project, through the few operations Vise needs.</summary>
public interface IVcs
{
    string Name { get; }

    /// <summary>The revision a reference (branch, tag, commit) stands for now.</summary>
    Task<string> ResolveAsync(string reference, CancellationToken cancellationToken);

    /// <summary>Tracked files of the working tree that differ from its revision.</summary>
    Task<IReadOnlyList<string>> LocalChangesAsync(CancellationToken cancellationToken);

    /// <summary>Writes the files of a revision into an empty folder.</summary>
    Task MaterializeAsync(string revision, string directory, CancellationToken cancellationToken);

    /// <summary>Creates a new branch on top of a revision, one commit per entry; returns the branch head.</summary>
    Task<string> PublishBranchAsync(string baseRevision, string branch, IReadOnlyList<PublishedCommit> commits, CancellationToken cancellationToken);

    /// <summary>Keeps these paths of a folder out of version control, in the system's own way.</summary>
    Task IgnoreAsync(string directory, IReadOnlyList<string> patterns, CancellationToken cancellationToken);
}

public sealed class VcsException(string message) : Exception(message);
