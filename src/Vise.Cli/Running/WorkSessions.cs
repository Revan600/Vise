using Vise.Config.Paths;
using Vise.Snapshots;
using Vise.Snapshots.Diff;
using Vise.Snapshots.Store;
using Vise.Tools.Sandbox;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>Wires a session's working copy, snapshots and the project's shared object store.</summary>
internal static class WorkSessions
{
    public static SnapshotStore Snapshots(string sessionDir) => new(Path.Combine(sessionDir, "snapshots"), TimeProvider.System);

    public static ObjectStore Objects(ProjectPaths project) => new(project.ObjectsDir);

    public static WorkSession Open(ProjectPaths project, string sessionDir, string slot) =>
        new(
            new WorkingCopyTracker(slot, WorkspaceSandbox.DefaultHidden, Path.Combine(sessionDir, "tracker.json")),
            Objects(project),
            Snapshots(sessionDir),
            [new TextDiffHandler(), new BinaryDiffHandler()]);
}
