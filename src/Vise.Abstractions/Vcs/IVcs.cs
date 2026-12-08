namespace Vise.Abstractions.Vcs;

/// <param name="Changes">Path to new content, or null for a deleted file.</param>
public sealed record PublishedCommit(string Message, IReadOnlyDictionary<string, byte[]?> Changes);

/// <summary>Where a line comes from: the revision that last changed it, or null for a line no revision has yet.</summary>
public sealed record BlameLine(int Line, string? Revision, string Date, string Author, string Summary);

public sealed record LogEntry(string Revision, string Date, string Author, string Subject);

/// <param name="Files">Changed paths, each with its status letter (A, M, D, R) and, when known, lines added and removed.</param>
public sealed record CommitInfo(string Revision, string Date, string Author, string Message, IReadOnlyList<string> Files);

/// <summary>A file as a commit's first parent had it (under its old path when the commit renamed it) and as the commit left it.</summary>
/// <param name="Before">Null when the parent did not have the file.</param>
/// <param name="After">Null when the commit deleted it.</param>
public sealed record CommitFile(byte[]? Before, byte[]? After);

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

    /// <summary>A working copy at a revision in a new folder, with the repository's history (the workspace of a branch review).</summary>
    Task CloneAsync(string revision, string directory, CancellationToken cancellationToken);

    /// <summary>The files that differ between two revisions, with their content at <paramref name="target"/>; null for a deleted file.</summary>
    Task<IReadOnlyDictionary<string, byte[]?>> ChangesAsync(string source, string target, CancellationToken cancellationToken);

    /// <summary>The paths of the files that differ between two revisions, without reading their content.</summary>
    Task<IReadOnlyList<string>> ChangedPathsAsync(string source, string target, CancellationToken cancellationToken);

    /// <summary>Creates a new branch on top of a revision, one commit per entry; returns the branch head.</summary>
    Task<string> PublishBranchAsync(string baseRevision, string branch, IReadOnlyList<PublishedCommit> commits, CancellationToken cancellationToken);

    /// <summary>Keeps these paths of a folder out of version control, in the system's own way.</summary>
    Task IgnoreAsync(string directory, IReadOnlyList<string> patterns, CancellationToken cancellationToken);

    /// <summary>
    /// Who last changed each line of <paramref name="content"/> (the file as it is now, work included), traced through the
    /// history of <paramref name="revision"/>; lines the history does not have get a null revision.
    /// </summary>
    Task<IReadOnlyList<BlameLine>> BlameAsync(string revision, string path, byte[] content, int startLine, int endLine, CancellationToken cancellationToken);

    /// <summary>
    /// Commits reachable from <paramref name="revision"/>, newest first; optionally touching a path, whose message matches
    /// a pattern, or that change how many times <paramref name="changedText"/> occurs (added or removed it).
    /// </summary>
    Task<IReadOnlyList<LogEntry>> LogAsync(string revision, string? path, string? messagePattern, string? changedText, int limit, CancellationToken cancellationToken);

    Task<CommitInfo> CommitAsync(string revision, CancellationToken cancellationToken);

    /// <summary>
    /// How a commit changed one file, named by its new path or, when the commit renamed it, its old one, against the
    /// commit's first parent as <see cref="CommitAsync"/> lists it; null when the commit did not change it.
    /// </summary>
    Task<CommitFile?> CommitFileAsync(string revision, string path, CancellationToken cancellationToken);

    /// <summary>Branches, remote ones included, whose history has the commit.</summary>
    Task<IReadOnlyList<string>> BranchesWithAsync(string revision, CancellationToken cancellationToken);

    /// <summary>The paths, relative to the repository root, that its ignore rules leave out, whether they exist or not.</summary>
    Task<IReadOnlySet<string>> IgnoredAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken);

    /// <summary>Untracked files and folders (trailing slash) of the working tree that its ignore rules leave out.</summary>
    Task<IReadOnlySet<string>> IgnoredEntriesAsync(CancellationToken cancellationToken);
}

public sealed class VcsException(string message) : Exception(message);
