using Vise.Abstractions.Env;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Env.Local;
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
        string.Equals(BuildAreaRoot(project, config).TrimEnd(Path.DirectorySeparatorChar), project.Root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            ? Journal(project, config)
            : null;

    public static IEnvironment Create(ProjectPaths project, ProjectConfig config, string sessionDir, Action<string> notify)
    {
        var settings = Config(config);
        if (settings.Kind != "local")
        {
            throw new ConfigException($"environment kind '{settings.Kind}' is not supported yet; known: local");
        }

        var area = new BuildArea(BuildAreaRoot(project, config), Path.Combine(StateDirectory(project, config), "lock"), Journal(project, config), WorkSessions.Objects(project));
        return new LocalEnvironment(config.Environment, area, new CommandRunner(TimeProvider.System), Path.Combine(sessionDir, "commands"), notify);
    }

    private static EnvironmentConfig Config(ProjectConfig config) =>
        config.Environments.TryGetValue(config.Environment, out var settings)
            ? settings
            : throw new ConfigException($"no environment '{config.Environment}' in .vise/vise.json");

    private static string StateDirectory(ProjectPaths project, ProjectConfig config) =>
        Path.Combine(project.ViseDir, "cache", "build-areas", config.Environment);
}
