using Vise.Abstractions.Env;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Env.Local;
using Vise.Env.Script;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>Builds the environment a project's configuration names.</summary>
internal static class Environments
{
    public static string BuildAreaRoot(ProjectPaths project, ProjectConfig config) =>
        Path.GetFullPath(Path.Combine(project.Root, Config(config).BuildArea));

    public static AppliedChanges Journal(ProjectPaths project, ProjectConfig config) =>
        new(Path.Combine(StateDirectory(project, config), "journal.json"), WorkSessions.Objects(project));

    /// <summary>
    /// When the build area is the project folder itself, readers of the folder must see originals while a build has
    /// another agent's changes applied; otherwise nothing applies changes to the folder agents read.
    /// </summary>
    public static AppliedChanges? ReaderJournal(ProjectPaths project, ProjectConfig config) =>
        Config(config).Kind == LocalKind
        && string.Equals(BuildAreaRoot(project, config).TrimEnd(Path.DirectorySeparatorChar), project.Root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            ? Journal(project, config)
            : null;

    public static IEnvironment Create(ProjectPaths project, ProjectConfig config, string sessionDir, Action<string> notify)
    {
        var settings = Config(config);
        var commands = Path.Combine(sessionDir, "commands");
        switch (settings.Kind)
        {
            case LocalKind:
                var area = new BuildArea(BuildAreaRoot(project, config), Path.Combine(StateDirectory(project, config), "lock"), Journal(project, config), WorkSessions.Objects(project));
                return new LocalEnvironment(config.Environment, area, new CommandRunner(TimeProvider.System), commands, notify);
            case ScriptKind:
                return new ScriptEnvironment(config.Environment,
                    settings.Script ?? throw new ConfigException($"environment '{config.Environment}' is a script but names no script"),
                    project.Root, commands);
            default:
                throw new ConfigException($"unknown environment kind '{settings.Kind}'; known: {LocalKind}, {ScriptKind}");
        }
    }

    private const string LocalKind = "local";
    private const string ScriptKind = "script";

    private static EnvironmentConfig Config(ProjectConfig config) =>
        config.Environments.TryGetValue(config.Environment, out var settings)
            ? settings
            : throw new ConfigException($"no environment '{config.Environment}' in .vise/vise.json");

    private static string StateDirectory(ProjectPaths project, ProjectConfig config) =>
        Path.Combine(project.ViseDir, "cache", "build-areas", config.Environment);
}
