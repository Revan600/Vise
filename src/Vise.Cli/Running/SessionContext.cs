using Vise.Abstractions.Vcs;
using Vise.CodeIntel;
using Vise.CodeIntel.Text;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Snapshots;

namespace Vise.Cli.Running;

/// <summary>A session opened for a run: its layer of changes, the files the tools see, the code index and the tool context.</summary>
internal sealed record SessionContext(WorkSession Session, CodeIndex Code, ToolContext Tools)
{
    public static SessionContext Open(
        ProjectPaths project, ProjectConfig config, string sessionDir, IVcs vcs, string revision, AgentRunner runner, CancellationToken cancellationToken)
    {
        var readerJournal = Environments.ReaderJournal(project, config);
        var session = WorkSessions.Open(project, sessionDir, readerJournal);
        session.EnsureBase();
        var text = new SourceText(config.Code.FallbackEncodings);
        var files = ReferenceTrees.Mount(session.Files, project, config);
        var code = CodeIndexes.Create(project, config, text,
            () => session.Files.Changes().ToDictionary(c => c.Key, c => c.Value is null ? null : session.Files.Read(c.Key), StringComparer.Ordinal),
            path => files.FileExists(path) ? files.Read(path) : null, readerJournal, runner, cancellationToken);
        return new SessionContext(session, code, new ToolContext(files, code, text, vcs, revision) { Project = ProjectToolsOf(project, config, runner.Warn) });
    }

    /// <summary>The project's own tools (<c>.vise/tools</c>) of a mode.</summary>
    public static Func<string, IReadOnlySet<string>, IReadOnlyList<Abstractions.Tools.ITool>> ProjectToolsOf(ProjectPaths project, ProjectConfig config, Action<string> warn)
    {
        var trees = ReferenceTrees.Roots(project, config).ToDictionary(t => t.Name, t => t.Root, StringComparer.Ordinal);
        return (mode, taken) => Vise.Tools.Project.ProjectTools.Load(project.ViseDir, project.Root, mode, trees, taken, warn);
    }
}
