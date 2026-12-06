using Vise.Abstractions.Tools;
using Vise.Abstractions.Vcs;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Text;
using Vise.Tools.Code;
using Vise.Tools.Docs;
using Vise.Tools.Edit;
using Vise.Tools.Files;
using Vise.Tools.History;
using Vise.Tools.Work;

namespace Vise.Cli.Running;

/// <summary>What the tools of a run work on: the files it sees, the code index, the project's encodings, the history of its base.</summary>
internal sealed record ToolContext(IWorkspaceFiles Files, CodeIndex Code, SourceText Text, IVcs Vcs, string Revision);

/// <summary>The built-in tools, grouped by what a mode needs.</summary>
internal static class ToolSets
{
    public static ITool[] Read(ToolContext c) =>
    [
        new ReadTool(c.Files, c.Text), new GrepTool(c.Files, c.Text), new FilesTool(c.Files),
        new MarkdownOutlineTool(c.Files, c.Text), new MarkdownSectionTool(c.Files, c.Text), new YamlOutlineTool(c.Files, c.Text),
        new SymbolsTool(c.Files, c.Code), new FindTool(c.Code), new RefsTool(c.Files, c.Code), new WritersTool(c.Files, c.Code),
        new WhyTool(c.Files, c.Vcs, c.Revision), new LogSearchTool(c.Vcs, c.Revision), new CommitInfoTool(c.Vcs),
    ];

    /// <summary>A reviewer reads, and sees the work's diff; it changes nothing.</summary>
    public static ITool[] Review(ToolContext c, IWorkChanges work) => [.. Read(c), new ChangesTool(work)];

    public static ITool[] Implement(ToolContext c, IWorkChanges work) =>
    [
        .. Read(c),
        new EditTool(c.Files, c.Text), new ReplaceInFilesTool(c.Files, c.Text), new WriteTool(c.Files, c.Text), new DeleteTool(c.Files), new RenameTool(c.Files),
        new RestoreTool(c.Files, work), new ChangesTool(work), new SnapshotTool(work),
    ];
}
