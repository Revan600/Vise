using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Text;
using Vise.Tools.Code;
using Vise.Tools.Docs;
using Vise.Tools.Edit;
using Vise.Tools.Files;
using Vise.Tools.Work;

namespace Vise.Cli.Running;

/// <summary>The built-in tools, grouped by what a mode needs.</summary>
internal static class ToolSets
{
    public static ITool[] Read(IWorkspaceFiles files, CodeIndex code, SourceText text) =>
    [
        new ReadTool(files, text), new GrepTool(files, text), new FilesTool(files),
        new MarkdownOutlineTool(files, text), new MarkdownSectionTool(files, text), new YamlOutlineTool(files, text),
        new SymbolsTool(files, code), new FindTool(code), new RefsTool(files, code), new WritersTool(files, code),
    ];

    public static ITool[] Implement(IWorkspaceFiles files, IWorkChanges work, CodeIndex code, SourceText text) =>
    [
        .. Read(files, code, text),
        new EditTool(files, text), new ReplaceInFilesTool(files, text), new WriteTool(files, text), new DeleteTool(files), new RenameTool(files),
        new RestoreTool(files, work), new ChangesTool(work), new SnapshotTool(work),
    ];
}
