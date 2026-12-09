using Vise.Abstractions.Tools;
using Vise.Abstractions.Vcs;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Text;
using Vise.Config.Project;
using Vise.Core.Agent;
using Vise.Testing;
using Vise.Testing.Gates;
using Vise.Tools.Edit;
using Vise.Tools.Files;
using Vise.Tools.History;
using Vise.Tools.Registry;
using Vise.Tools.Work;

namespace Vise.Cli.Running;

/// <summary>What the tools of a run work on: the files it sees, the code index, the project's encodings, the history of its base.</summary>
internal sealed record ToolContext(IWorkspaceFiles Files, CodeIndex Code, SourceText Text, IVcs Vcs, string Revision)
{
    /// <summary>The project's own tools of a mode, given the built-in names they may not take.</summary>
    public Func<string, IReadOnlySet<string>, IReadOnlyList<ITool>> Project { get; init; } = (_, _) => [];

    /// <summary>The built-in tools as the project configures them.</summary>
    public ToolsConfig Settings { get; init; } = new();

    public Action<string> Warn { get; init; } = _ => { };

    /// <summary>Workspace-relative mount paths of the read-only reference trees.</summary>
    public IReadOnlyCollection<string> Trees { get; init; } = [];

    /// <summary>The live workspace underneath an overlay (for <c>read</c> with <c>from: "workspace"</c>); null when not in an overlay or blind.</summary>
    public IWorkspaceFiles? LiveFiles { get; init; }

    /// <summary>Returns the session's current base revision (may advance as the overlay rebases onto a moved workspace).</summary>
    public Func<string>? CurrentRevision { get; init; }
}

/// <summary>The built-in tools, grouped by what a mode needs.</summary>
internal static class ToolSets
{
    /// <summary>A researcher reads.</summary>
    public static ITool[] Read(ToolContext c) => [.. Configured(c, Reading(c)), .. c.Project("research", BuiltIn(c))];

    /// <summary>A reviewer reads, and sees the work's diff; it changes nothing.</summary>
    public static ITool[] Review(ToolContext c, IWorkChanges work) =>
        [.. Configured(c, [.. Reading(c), new ChangesTool(work)]), .. c.Project("review", BuiltIn(c))];

    /// <param name="runTests">The project's tests, when it has them.</param>
    /// <param name="assertions">The test-changes check's view of the tests, when it runs: the tools that write files tell of inversions.</param>
    public static ITool[] Implement(ToolContext c, IWorkChanges work, ITool? runTests = null, AssertionChanges? assertions = null) =>
        [.. Configured(c, [.. Implementing(c, work).Select(t => Noticing(t, assertions)), .. runTests is null ? [] : new[] { runTests }]),
            .. c.Project("implement", BuiltIn(c))];

    private static ITool Noticing(ITool tool, AssertionChanges? assertions) =>
        assertions is not null && tool.Access == ToolAccess.Write ? new FlipNoticeTool(tool, assertions) : tool;

    /// <summary>The reminder to batch calls of the tools that take several targets, when the project asks for it.</summary>
    public static BatchNudge? Nudge(ProjectConfig config) => config.Prompts.BatchNudge
        ? new BatchNudge(
        [
            new Batchable("read", "more", ReadTool.TargetKeys, ReadTool.MaxTargets, ReadsOn: true),
            new Batchable("grep", "more_patterns", ["pattern", "path", "glob", "context", "ignore_case", "fixed_string", "raw", "writes", "arguments"], GrepTool.MaxPatterns, ItemKey: "pattern"),
            new Batchable("edit", "more", ["path", "old_string", "new_string", "replace_all"], EditTool.MaxEdits),
        ])
        : null;

    // A disabled built-in name is free for a project tool, so a project can replace a built-in tool with its own.
    private static HashSet<string> BuiltIn(ToolContext c) =>
        [.. Names(c).Except(c.Settings.Disable)];

    private static HashSet<string> Names(ToolContext c) =>
        [.. Implementing(c, new NoWork()).Select(t => t.Schema.Name), RunTestsTool.Name];

    /// <summary>The project's changes to the built-in tools: some left out, some described its way.</summary>
    private static IEnumerable<ITool> Configured(ToolContext c, ITool[] tools)
    {
        var names = Names(c);
        foreach (var unknown in c.Settings.Disable.Concat(c.Settings.Describe.Keys).Where(n => !names.Contains(n)).Distinct())
        {
            c.Warn($"tools: no built-in tool {unknown}");
        }

        foreach (var tool in tools)
        {
            if (c.Settings.Disable.Contains(tool.Schema.Name))
            {
                continue;
            }

            yield return c.Settings.Describe.TryGetValue(tool.Schema.Name, out var text) ? new DescribedTool(tool, text) : tool;
        }
    }

    private static ITool[] Reading(ToolContext c) =>
    [
        // What is at a place (lines, a definition, a section, an outline) and where things are (text, names, writes): read and grep do all of it.
        new ReadTool(c.Files, c.Text, c.Code, c.Settings.Read, c.LiveFiles), new GrepTool(c.Files, c.Text, c.Code, c.Settings.Grep), new FilesTool(c.Files, c.Trees),
        new WhyTool(c.Files, c.Vcs, c.Revision), new LogSearchTool(c.Vcs, c.Revision), new CommitInfoTool(c.Files, c.Vcs, c.Revision, WorkSessions.Diffs),
    ];

    private static ITool[] Implementing(ToolContext c, IWorkChanges work) =>
    [
        .. Reading(c),
        new EditTool(c.Files, c.Text), new ReplaceInFilesTool(c.Files, c.Text), new WriteTool(c.Files, c.Text, p => work.BaseContent(p) is not null), new DeleteTool(c.Files), new RenameTool(c.Files),
        new RestoreTool(c.Files, work), new ChangesTool(work), new SnapshotTool(work),
    ];

    // Stands in for a session where only the names of the built-in tools are wanted; no tool is called on it.
    private sealed class NoWork : IWorkChanges
    {
        public string Diff(string? path = null) => throw new NotSupportedException();

        public SnapshotSummary Snapshot(string message) => throw new NotSupportedException();

        public IReadOnlyDictionary<string, byte[]?> PendingChanges() => throw new NotSupportedException();

        public byte[]? BaseContent(string path) => throw new NotSupportedException();

        public MergedWork MergeOntoLatestBase() => throw new NotSupportedException();

        public bool Restore(string path) => throw new NotSupportedException();

        public bool RestoreToSnapshot(string path) => throw new NotSupportedException();

        public void Adopt(IReadOnlyDictionary<string, byte[]?> files) => throw new NotSupportedException();
    }
}
