using Vise.Abstractions.Work;
using Vise.Config.Paths;
using Vise.Snapshots;
using Vise.Snapshots.Diff;
using Vise.Snapshots.Store;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>Wires a session's layer of changes, its snapshots and the project's shared object store.</summary>
internal static class WorkSessions
{
    public static WorkspacePaths Paths => new(WorkspacePaths.DefaultHidden);

    public static SnapshotStore Snapshots(string sessionDir) => new(Path.Combine(sessionDir, "snapshots"), TimeProvider.System);

    public static ObjectStore Objects(ProjectPaths project) => new(project.ObjectsDir);

    /// <param name="journal">The journal of a build area that is the project folder itself, so reads see originals during builds.</param>
    public static OverlayFiles Overlay(ProjectPaths project, string sessionDir, AppliedChanges? journal = null) =>
        new(project.Root, Paths, Path.Combine(sessionDir, "overlay"), Objects(project), journal);

    /// <summary>How a file's change is shown, in the work and in the history alike.</summary>
    public static IReadOnlyList<IDiffHandler> Diffs { get; } = [new TextDiffHandler(), new BinaryDiffHandler()];

    public static WorkSession Open(ProjectPaths project, string sessionDir, AppliedChanges? journal = null) =>
        new(Overlay(project, sessionDir, journal), Objects(project), Snapshots(sessionDir), Diffs)
        {
            DiffFile = Path.Combine(sessionDir, Contracts.Host.SessionFiles.ChangesDiff),
        };
}
