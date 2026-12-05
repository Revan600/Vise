using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Edit;
using Vise.Tools.Files;
using Vise.Tools.Sandbox;
using Vise.Tools.Work;

namespace Vise.Cli.Running;

/// <summary>The built-in tools, grouped by what a mode needs.</summary>
internal static class ToolSets
{
    public static ITool[] Read(WorkspaceSandbox sandbox) => [new ReadTool(sandbox), new GrepTool(sandbox), new FilesTool(sandbox)];

    public static ITool[] Implement(WorkspaceSandbox sandbox, IWorkChanges work) =>
    [
        .. Read(sandbox),
        new EditTool(sandbox), new WriteTool(sandbox), new DeleteTool(sandbox), new RenameTool(sandbox),
        new ChangesTool(work), new SnapshotTool(work),
    ];
}
