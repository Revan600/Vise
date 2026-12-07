using System.Security.Cryptography;
using System.Text;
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
using Vise.Vcs.Git;
using Vise.Workspace;

namespace Vise.Cli.Running;

/// <summary>Builds the environment a project's configuration names.</summary>
internal static class Environments
{
    private const string LocalKind = "local";
    private const string ScriptKind = "script";
    private const string SshKind = "ssh";
    private static readonly string[] DefaultKeys = ["id_ed25519", "id_ecdsa", "id_rsa"];

    /// <summary>Makes the environment named on the command line (a CI job's, say) the one a run builds in; null keeps the configured one.</summary>
    public static void Choose(ProjectConfig config, string? chosen)
    {
        if (chosen is null)
        {
            return;
        }

        config.Environment = config.Environments.ContainsKey(chosen)
            ? chosen
            : throw new ConfigException($"--environment {chosen}: no such environment in .vise/vise.json; known: {string.Join(", ", config.Environments.Keys)}");
    }

    public static AppliedChanges Journal(ProjectPaths project, ProjectConfig config) => Journal(project, StateDirectory(project, config));

    /// <summary>
    /// When a local build area of any environment is the project folder itself, readers of the folder must see originals
    /// while a build there has another agent's changes applied; otherwise nothing applies changes to the folder agents read.
    /// </summary>
    public static AppliedChanges? ReaderJournal(ProjectPaths project, ProjectConfig config)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Root));
        foreach (var (name, settings) in config.Environments)
        {
            if (settings.Kind != LocalKind || !ProjectPaths.FolderName(name))
            {
                continue;
            }

            foreach (var (area, state) in LocalAreas(project, name, settings))
            {
                if (string.Equals(area, root, StringComparison.OrdinalIgnoreCase))
                {
                    return Journal(project, state);
                }
            }
        }

        return null;
    }

    public static IEnvironment Create(ProjectPaths project, ProjectConfig config, IVcs vcs, string sessionDir, Action<string> notify)
    {
        var settings = Config(config);
        var commands = Path.Combine(sessionDir, "commands");
        switch (settings.Kind)
        {
            case LocalKind:
                var excluded = settings.IgnoreWritten.Select(Glob.Matcher).ToList();
                var areas = new List<LocalArea>();
                var projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Root));
                var readers = ReaderJournal(project, config);
                foreach (var (root, state) in LocalAreas(project, config.Environment, settings))
                {
                    var files = new LocalAreaFiles(root);
                    var area = new BuildArea(files, new FileLock(Path.Combine(state, "lock")), Journal(project, state), WorkSessions.Objects(project));
                    // An area apart from the project folder is brought to the base the agent reads before each build.
                    var areaRoot = root;
                    var sync = string.Equals(root, projectRoot, StringComparison.OrdinalIgnoreCase)
                        ? null
                        : new AreaBaseSync(files, vcs, () => ProjectSetup.IsGitCheckout(areaRoot) ? new GitVcs(areaRoot) : null,
                            path => Live(project, readers, path), Path.Combine(state, "base.txt"));
                    // The area holds the project's files under the same relative paths, so the project's ignore rules judge them.
                    var sources = settings.WatchSources
                        ? new SourceWatch(
                            new WorkingCopyTracker(area.Root, WorkspacePaths.DefaultHidden, Path.Combine(state, "sources.bin")),
                            vcs.IgnoredAsync, path => excluded.Any(e => e(path)))
                        : null;
                    areas.Add(new LocalArea(area, sources, sync));
                }

                return new LocalEnvironment(config.Environment, areas, new CommandRunner(TimeProvider.System), commands, notify);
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

    // A file of the project folder as its readers see it: while a build there has changes applied, the original.
    private static byte[]? Live(ProjectPaths project, AppliedChanges? readers, string path)
    {
        if (readers?.Original(path) is { } original)
        {
            return original.Exists ? original.Content : null;
        }

        var full = Path.Combine(project.Root, path);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    private static string StateDirectory(ProjectPaths project, ProjectConfig config) => StateDirectory(project, config.Environment);

    private static string StateDirectory(ProjectPaths project, string environment) => Path.Combine(project.ViseDir, "cache", "build-areas", environment);

    private static AppliedChanges Journal(ProjectPaths project, string state) => new(Path.Combine(state, "journal.json"), WorkSessions.Objects(project));

    /// <summary>
    /// A local environment's build areas, each with the folder of its state (lock, journal, source watch). One area keeps
    /// the environment's folder; areas of a pool have one each, named by the area's path, so a reordered list still finds
    /// the journal of an area a dead run left changed.
    /// </summary>
    private static List<(string Root, string State)> LocalAreas(ProjectPaths project, string environment, EnvironmentConfig settings)
    {
        string Full(string area) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(project.Root, area)));
        if (settings.BuildAreas.Count == 0)
        {
            return [(Full(settings.BuildArea), StateDirectory(project, environment))];
        }

        if (settings.BuildArea != ".")
        {
            throw new ConfigException($"environment '{environment}' sets both buildArea and buildAreas; keep one");
        }

        var areas = new List<(string Root, string State)>();
        foreach (var root in settings.BuildAreas.Select(Full))
        {
            if (areas.Any(a => string.Equals(a.Root, root, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ConfigException($"environment '{environment}' lists the build area {root} twice");
            }

            areas.Add((root, Path.Combine(StateDirectory(project, environment), AreaKey(root))));
        }

        return areas;
    }

    // Paths that differ only in case are the same folder on the machines builds run on.
    private static string AreaKey(string root) => "area-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant())))[..12];
}
