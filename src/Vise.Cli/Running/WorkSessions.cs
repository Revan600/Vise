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

    public static OverlayFiles Overlay(ProjectPaths project, string sessionDir) =>
        new(project.Root, Paths, Path.Combine(sessionDir, "overlay"), Objects(project));

    public static WorkSession Open(ProjectPaths project, string sessionDir) =>
        new(Overlay(project, sessionDir), Objects(project), Snapshots(sessionDir), [new TextDiffHandler(), new BinaryDiffHandler()]);
}
