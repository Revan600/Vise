using Vise.Abstractions.Env;
using Vise.Abstractions.Vcs;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Env.Local;
using Vise.Env.Script;
using Vise.Env.Ssh;
using Vise.Tools.Files;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>Builds the environment a project's configuration names.</summary>
internal static class Environments
{
    private const string LocalKind = "local";
    private const string ScriptKind = "script";
    private const string SshKind = "ssh";
    private static readonly string[] DefaultKeys = ["id_ed25519", "id_ecdsa", "id_rsa"];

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

    public static IEnvironment Create(ProjectPaths project, ProjectConfig config, IVcs vcs, string sessionDir, Action<string> notify)
    {
        var settings = Config(config);
        var commands = Path.Combine(sessionDir, "commands");
        switch (settings.Kind)
        {
            case LocalKind:
                var area = new BuildArea(new LocalAreaFiles(BuildAreaRoot(project, config)), new FileLock(Path.Combine(StateDirectory(project, config), "lock")),
                    Journal(project, config), WorkSessions.Objects(project));
                var excluded = settings.IgnoreWritten.Select(Glob.Matcher).ToList();
                // The area holds the project's files under the same relative paths, so the project's ignore rules judge them.
                var sources = settings.WatchSources
                    ? new SourceWatch(
                        new WorkingCopyTracker(area.Root, WorkspacePaths.DefaultHidden, Path.Combine(StateDirectory(project, config), "sources.bin")),
                        vcs.IgnoredAsync, path => excluded.Any(e => e(path)))
                    : null;
                return new LocalEnvironment(config.Environment, area, new CommandRunner(TimeProvider.System), commands, notify, sources);
            case ScriptKind:
                return new ScriptEnvironment(config.Environment, Script(config, settings), project.Root, Path.GetFileName(sessionDir), commands);
            case SshKind:
                return new SshEnvironment(config.Environment, Ssh(config, settings), Journal(project, config), WorkSessions.Objects(project),
                    new CommandRunner(TimeProvider.System), commands, notify, TimeProvider.System, BaseFiles(project, config, settings));
            default:
                throw new ConfigException($"unknown environment kind '{settings.Kind}'; known: {LocalKind}, {ScriptKind}, {SshKind}");
        }
    }

    private static Func<IReadOnlyList<LiveFile>>? BaseFiles(ProjectPaths project, ProjectConfig config, EnvironmentConfig settings) => settings.Sync switch
    {
        "none" => null,
        "manifest" => () => LiveFiles.Scan(
            new WorkingCopyTracker(project.Root, WorkspacePaths.DefaultHidden, Path.Combine(StateDirectory(project, config), "base.bin")),
            _ => true, WorkSessions.Objects(project)),
        var other => throw new ConfigException($"environment '{config.Environment}': unknown sync '{other}'; known: none, manifest"),
    };

    private static string Script(ProjectConfig config, EnvironmentConfig settings)
    {
        var script = Required(config, settings.Script, "script");
        var unknown = ScriptEnvironment.UnknownPlaceholders(script);
        return unknown.Count == 0
            ? script
            : throw new ConfigException($"environment '{config.Environment}': unknown {string.Join(", ", unknown)} in script; known: {string.Join(", ", ScriptEnvironment.Placeholders)}");
    }

    private static SshSettings Ssh(ProjectConfig config, EnvironmentConfig settings)
    {
        if (settings.BuildArea == ".")
        {
            throw new ConfigException($"environment '{config.Environment}' is ssh; set buildArea to the folder on {settings.Host}");
        }

        var user = UserPaths.FromEnvironment();
        var key = settings.KeyFile is { Length: > 0 } configured
            ? user.Expand(configured)
            : DefaultKeys.Select(k => user.Expand($"~/.ssh/{k}")).FirstOrDefault(File.Exists)
              ?? throw new ConfigException($"environment '{config.Environment}' names no keyFile and ~/.ssh has no {string.Join(", ", DefaultKeys)}");
        return new SshSettings(Required(config, settings.Host, "host"), settings.Port, Required(config, settings.User, "user"), key,
            settings.HostKey ?? "", settings.BuildArea);
    }

    private static string Required(ProjectConfig config, string? value, string setting) =>
        value is { Length: > 0 } ? value : throw new ConfigException($"environment '{config.Environment}' needs '{setting}'");

    // An environment's name is also the folder of its build state.
    private static EnvironmentConfig Config(ProjectConfig config) =>
        !ProjectPaths.FolderName(config.Environment)
            ? throw new ConfigException($"environment name '{config.Environment}' in .vise/vise.json: use letters, digits, '.', '-' and '_'")
            : config.Environments.TryGetValue(config.Environment, out var settings)
                ? settings
                : throw new ConfigException($"no environment '{config.Environment}' in .vise/vise.json");

    private static string StateDirectory(ProjectPaths project, ProjectConfig config) =>
        Path.Combine(project.ViseDir, "cache", "build-areas", config.Environment);
}
