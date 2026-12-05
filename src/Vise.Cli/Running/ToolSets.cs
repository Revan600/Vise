using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Edit;
using Vise.Tools.Files;
using Vise.Tools.Work;

namespace Vise.Cli.Running;

/// <summary>The built-in tools, grouped by what a mode needs.</summary>
internal static class ToolSets
{
    public static ITool[] Read(IWorkspaceFiles files) => [new ReadTool(files), new GrepTool(files), new FilesTool(files)];

    public static ITool[] Implement(IWorkspaceFiles files, IWorkChanges work) =>
    [
        .. Read(files),
        new EditTool(files), new WriteTool(files), new DeleteTool(files), new RenameTool(files),
        new ChangesTool(work), new SnapshotTool(work),
    ];
}
