using System.Text.Json;
using System.Text.RegularExpressions;
using Vise.Abstractions.Work;
using Vise.Config.Json;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Providers;

namespace Vise.Config.Validation;

/// <summary>One configuration problem found during validation.</summary>
/// <param name="Severity"><c>error</c> (blocks a run) or <c>warning</c> (worth checking).</param>
/// <param name="Code">Stable machine-readable code.</param>
/// <param name="Path">Config file or dotted field path.</param>
/// <param name="Message">Short explanation of what is wrong.</param>
/// <param name="Fix">Actionable hint or command to fix it.</param>
public sealed record ValidationIssue(string Severity, string Code, string Path, string Message, string? Fix = null);

/// <summary>Validates project configuration, provider catalog, and API key availability without calling any model.</summary>
public static class ConfigValidator
{
    public const string Error = "error";
    public const string Warning = "warning";

    public static readonly IReadOnlyList<string> ResultFormats = ["trx", "junit", "xunit", "lines", "exit-code"];
    public static readonly IReadOnlyList<string> EnvironmentKinds = ["local", "script", "ssh"];
    public static readonly IReadOnlyList<string> SshSyncModes = ["none", "manifest"];

    private static readonly HashSet<string> FormatSet = new(ResultFormats, StringComparer.Ordinal);
    private static readonly HashSet<string> KindSet = new(EnvironmentKinds, StringComparer.Ordinal);
    private static readonly HashSet<string> SyncSet = new(SshSyncModes, StringComparer.Ordinal);

    /// <summary>Validates <c>.vise/vise.json</c> and <c>.vise/local.json</c> strictly against the schema and filesystem.</summary>
    public static (ProjectConfig? Config, List<ValidationIssue> Issues) ValidateProject(
        ProjectPaths project, ProviderCatalog? providers = null, ApiKeyResolver? keys = null)
    {
        var issues = new List<ValidationIssue>();
        ProjectConfig? config;
        try
        {
            var (merged, source) = ProjectConfigLoader.ReadMerged(project.ViseDir);
            config = merged is null ? new ProjectConfig() : ProjectConfigLoader.ParseStrict(merged, Path.Combine(project.ViseDir, source));
        }
        catch (ConfigException e)
        {
            issues.Add(new ValidationIssue(Error, "invalid_project_config", ProjectConfigLoader.FileName, e.Message,
                "Run 'vise init --schema project' to inspect valid fields."));
            return (null, issues);
        }

        ValidateEnvironment(project, config, issues);
        ValidateTests(config, issues);
        ValidateHistory(config, issues);
        ValidateWindows(config, providers, issues);
        ValidateTrees(project, config, issues);
        ValidateReview(config, providers, keys, issues);
        return (config, issues);
    }

    /// <summary>Validates <c>~/.vise/providers.json</c> strictly and verifies each enabled provider has a resolvable key.</summary>
    public static (ProviderCatalog? Catalog, List<ValidationIssue> Issues) ValidateProviders(
        UserPaths userPaths, Func<string, string?> environment)
    {
        var issues = new List<ValidationIssue>();
        if (!File.Exists(userPaths.ProvidersFile))
        {
            issues.Add(new ValidationIssue(Error, "missing_providers", userPaths.ProvidersFile,
                $"No providers file at {userPaths.ProvidersFile}.",
                "Run 'vise init provider --name <name> --api openAi --url <url> --model <model> --key-env <ENV>' to add one."));
            return (null, issues);
        }

        ProvidersFile file;
        try
        {
            file = JsonSerializer.Deserialize(File.ReadAllText(userPaths.ProvidersFile, JsonFiles.Utf8NoBom), StrictConfigJsonContext.Default.ProvidersFile)
                ?? throw new ConfigException($"{userPaths.ProvidersFile} is empty");
        }
        catch (Exception e) when (e is JsonException or ConfigException)
        {
            issues.Add(new ValidationIssue(Error, "invalid_providers_config", userPaths.ProvidersFile, e.Message,
                "Run 'vise init --schema providers' to inspect valid fields."));
            return (null, issues);
        }

        var catalog = new ProviderCatalog(file.Providers, file.Pool);
        var keys = new ApiKeyResolver(userPaths, environment);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usableImplementers = 0;

        foreach (var provider in catalog.Providers)
        {
            var field = $"providers.{provider.Name}";
            if (!seen.Add(provider.Name))
            {
                issues.Add(new ValidationIssue(Error, "duplicate_provider", field, $"Duplicate provider name '{provider.Name}'."));
            }

            try
            {
                ProviderCatalogWriter.ValidateEntry(provider);
            }
            catch (ConfigException e)
            {
                issues.Add(new ValidationIssue(Error, "invalid_provider", field, e.Message));
            }

            if (!provider.Enabled)
            {
                continue;
            }

            if (!provider.ReviewOnly)
            {
                usableImplementers++;
            }

            try
            {
                keys.Resolve(provider);
            }
            catch (ConfigException e)
            {
                issues.Add(new ValidationIssue(Error, "missing_api_key", field, e.Message,
                    $"Set {provider.KeyEnv ?? "keyEnv"} or pipe the key into 'vise init provider --name {provider.Name} --key-stdin'."));
            }
        }

        if (usableImplementers == 0)
        {
            issues.Add(new ValidationIssue(Error, "no_enabled_provider", userPaths.ProvidersFile,
                "No enabled non-reviewOnly provider is configured.",
                "Run 'vise init provider --name <name> --api openAi --url <url> --model <model> --key-env <ENV>'."));
        }

        return (catalog, issues);
    }

    private static void ValidateEnvironment(ProjectPaths project, ProjectConfig config, List<ValidationIssue> issues)
    {
        if (!ProjectPaths.FolderName(config.Environment))
        {
            issues.Add(new ValidationIssue(Error, "invalid_environment_name", "environment",
                $"Environment name '{config.Environment}' is not a valid folder name."));
            return;
        }

        if (!config.Environments.TryGetValue(config.Environment, out var env))
        {
            issues.Add(new ValidationIssue(Error, "missing_environment", "environment",
                $"Environment '{config.Environment}' is not defined under environments."));
            return;
        }

        var prefix = $"environments.{config.Environment}";
        if (!KindSet.Contains(env.Kind))
        {
            issues.Add(new ValidationIssue(Error, "invalid_environment_kind", $"{prefix}.kind",
                $"Unknown environment kind '{env.Kind}'; known: {string.Join(", ", EnvironmentKinds)}."));
            return;
        }

        if (env.Kind != "local" && env.BuildAreas.Count > 0)
        {
            issues.Add(new ValidationIssue(Error, "build_areas_not_local", $"{prefix}.buildAreas",
                $"buildAreas is for local environments; '{config.Environment}' is {env.Kind}."));
        }

        if (env.Kind == "local")
        {
            if (env.BuildAreas.Count > 0 && env.BuildArea != ".")
            {
                issues.Add(new ValidationIssue(Error, "build_area_and_areas", $"{prefix}.buildAreas",
                    $"Environment '{config.Environment}' sets both buildArea and buildAreas; keep one."));
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (folder, key) in env.BuildAreas.Count > 0
                ? env.BuildAreas.Select((a, i) => (a, $"{prefix}.buildAreas[{i}]"))
                : [(env.BuildArea, $"{prefix}.buildArea")])
            {
                var area = Path.GetFullPath(Path.Combine(project.Root, folder));
                if (!Directory.Exists(area))
                {
                    issues.Add(new ValidationIssue(Error, "missing_build_area", key, $"Local build area '{folder}' does not exist ({area})."));
                }

                if (!seen.Add(Path.TrimEndingDirectorySeparator(area)))
                {
                    issues.Add(new ValidationIssue(Error, "duplicate_build_area", key, $"Build area '{folder}' is listed twice."));
                }
            }
        }
        else if (env.Kind == "script")
        {
            if (string.IsNullOrWhiteSpace(env.Script))
            {
                issues.Add(new ValidationIssue(Error, "missing_script", $"{prefix}.script",
                    $"Script environment '{config.Environment}' requires 'script'."));
            }
        }
        else if (env.Kind == "ssh")
        {
            if (string.IsNullOrWhiteSpace(env.Host))
            {
                issues.Add(new ValidationIssue(Error, "missing_ssh_host", $"{prefix}.host", $"SSH environment '{config.Environment}' requires 'host'."));
            }

            if (string.IsNullOrWhiteSpace(env.User))
            {
                issues.Add(new ValidationIssue(Error, "missing_ssh_user", $"{prefix}.user", $"SSH environment '{config.Environment}' requires 'user'."));
            }

            if (env.BuildArea == ".")
            {
                issues.Add(new ValidationIssue(Error, "invalid_ssh_build_area", $"{prefix}.buildArea",
                    $"SSH environment '{config.Environment}' must set buildArea to a folder on the remote host."));
            }

            if (!SyncSet.Contains(env.Sync))
            {
                issues.Add(new ValidationIssue(Error, "invalid_ssh_sync", $"{prefix}.sync",
                    $"Unknown sync mode '{env.Sync}'; known: {string.Join(", ", SshSyncModes)}."));
            }
        }
    }

    private static void ValidateTests(ProjectConfig config, List<ValidationIssue> issues)
    {
        if (config.Tests is not { } tests || string.IsNullOrWhiteSpace(tests.Command))
        {
            issues.Add(new ValidationIssue(Error, "missing_tests", "tests.command",
                "No test command is configured in .vise/vise.json.",
                "Run 'vise init --preset <dotnet|node|python|rust|go>' or 'vise init --test-cmd \"...\"'."));
            return;
        }

        if (!FormatSet.Contains(tests.Results.Format))
        {
            issues.Add(new ValidationIssue(Error, "invalid_result_format", "tests.results.format",
                $"Unknown test result format '{tests.Results.Format}'; known: {string.Join(", ", ResultFormats)}."));
        }

        if (tests.Results.Format == "lines")
        {
            CheckRegex(tests.Results.PassPattern, "tests.results.passPattern", issues, requireGroup: "name");
            CheckRegex(tests.Results.FailPattern, "tests.results.failPattern", issues, requireGroup: "name");
        }

        CheckRegex(tests.AssertionPattern, "tests.assertionPattern", issues);
        CheckRegex(tests.SkipPattern, "tests.skipPattern", issues);
        if (tests.Selection is { } selection)
        {
            CheckRegex(selection.NamePattern, "tests.selection.namePattern", issues);
            if (!SelectionConfig.NameKinds.Contains(selection.Names))
            {
                issues.Add(new ValidationIssue(Error, "invalid_selection_names", "tests.selection.names",
                    $"Unknown kind of test names '{selection.Names}'; known: {string.Join(", ", SelectionConfig.NameKinds)}."));
            }
        }

        for (var i = 0; i < tests.OppositePairs.Count; i++)
        {
            var pair = tests.OppositePairs[i];
            if (pair.Count != 2)
            {
                issues.Add(new ValidationIssue(Error, "invalid_opposite_pair", $"tests.oppositePairs[{i}]",
                    "Each oppositePairs entry must have exactly two regular expressions."));
                continue;
            }

            CheckRegex(pair[0], $"tests.oppositePairs[{i}][0]", issues);
            CheckRegex(pair[1], $"tests.oppositePairs[{i}][1]", issues);
        }

        if (tests.Files.Count == 0)
        {
            issues.Add(new ValidationIssue(Warning, "empty_test_files", "tests.files",
                "tests.files is empty; the test-changes gate will not know which files are tests.",
                "Set tests.files globs (e.g. [\"tests/**\"]) via 'vise init --test-files \"tests/**\"'."));
        }
    }

    private static void ValidateHistory(ProjectConfig config, List<ValidationIssue> issues)
    {
        var h = config.History;
        if (h.Trim != HistoryTrim.Off && h.WindowTokens > 0 && h.WindowTokens <= h.KeepTokens)
        {
            issues.Add(new ValidationIssue(Error, "invalid_window_tokens", "history.windowTokens",
                $"history.windowTokens ({h.WindowTokens}) must be larger than history.keepTokens ({h.KeepTokens})."));
        }

        if (h.TriggerTokens is not null || h.MinTokens is not null)
        {
            issues.Add(new ValidationIssue(Warning, "unused_history_keys", "history",
                "history.triggerTokens and history.minTokens no longer do anything: trims are made only near the model's window.",
                "Remove them from the file."));
        }

        var c = h.Compact;
        if (c.TailTurns < 1 || c.TailTokens < 1 || c.WindowShare is <= 0 or > 1)
        {
            issues.Add(new ValidationIssue(Error, "invalid_compact", "history.compact",
                $"history.compact needs tailTurns and tailTokens of at least 1 and a windowShare above 0 and at most 1 (it has {c.TailTurns}, {c.TailTokens} and {c.WindowShare})."));
        }
    }

    // providers.json is the machine's and keepTokens the project's: a provider this project could not run on is a warning,
    // not an error for every project; a run on it stops at its start with the reason.
    private static void ValidateWindows(ProjectConfig config, ProviderCatalog? providers, List<ValidationIssue> issues)
    {
        if (config.History.Trim == HistoryTrim.Off || providers is null)
        {
            return;
        }

        foreach (var provider in providers.Providers.Where(p => p.Enabled && p.WindowTokens > 0 && p.WindowTokens <= config.History.KeepTokens))
        {
            issues.Add(new ValidationIssue(Warning, "window_under_kept_tokens", $"providers.{provider.Name}.windowTokens",
                $"{provider.Name} has a context window of {provider.WindowTokens} tokens, not larger than history.keepTokens ({config.History.KeepTokens}); a run on it stops at its start.",
                "Lower history.keepTokens in .vise/local.json for runs on this model."));
        }
    }

    private static void ValidateTrees(ProjectPaths project, ProjectConfig config, List<ValidationIssue> issues)
    {
        var user = UserPaths.FromEnvironment();
        var mounts = new List<string>();
        foreach (var (raw, folder) in config.Trees)
        {
            if (!TreeMount.TryNormalize(raw, out var mount, out var error))
            {
                issues.Add(new ValidationIssue(Error, "invalid_tree_mount", $"trees.{raw}",
                    $"Reference tree mount '{raw}' is invalid: {error}."));
                continue;
            }

            if (mounts.FirstOrDefault(m => TreeMount.Overlaps(m, mount)) is { } other)
            {
                issues.Add(new ValidationIssue(Error, "overlapping_tree_mount", $"trees.{raw}",
                    $"Reference tree mount '{mount}' overlaps '{other}'."));
            }
            else
            {
                mounts.Add(mount);
            }

            var resolved = Path.GetFullPath(Path.Combine(project.Root, user.Expand(folder)));
            if (!Directory.Exists(resolved))
            {
                issues.Add(new ValidationIssue(Error, "missing_tree", $"trees.{raw}",
                    $"Reference tree '{mount}' folder '{folder}' does not exist ({resolved})."));
            }

            var target = Path.Combine(project.Root, mount.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
            {
                issues.Add(new ValidationIssue(Warning, "shadowed_tree_mount", $"trees.{raw}",
                    $"Reference tree mount '{mount}' overlays existing workspace path '{mount}' as read-only."));
            }
        }
    }

    private static void ValidateReview(ProjectConfig config, ProviderCatalog? providers, ApiKeyResolver? keys, List<ValidationIssue> issues)
    {
        if (config.Review.DeltaPreloadChars < 0)
        {
            issues.Add(new ValidationIssue(Error, "invalid_review_preload", "review.deltaPreloadChars",
                $"review.deltaPreloadChars ({config.Review.DeltaPreloadChars}) must be 0 or greater."));
        }

        if (config.Review.Provider is not { Length: > 0 } name || providers is null)
        {
            return;
        }

        var match = providers.Providers.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            issues.Add(new ValidationIssue(Error, "missing_review_provider", "review.provider",
                $"Review provider '{name}' is not in providers.json.",
                $"Add it with 'vise init provider --name {name} ...' or update review.provider."));
            return;
        }

        if (keys is not null)
        {
            try
            {
                keys.Resolve(match);
            }
            catch (ConfigException e)
            {
                issues.Add(new ValidationIssue(Error, "missing_review_api_key", "review.provider", e.Message));
            }
        }
    }

    private static void CheckRegex(string pattern, string path, List<ValidationIssue> issues, string? requireGroup = null)
    {
        try
        {
            var regex = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (requireGroup is not null && regex.GroupNumberFromName(requireGroup) < 0)
            {
                issues.Add(new ValidationIssue(Error, "missing_regex_group", path,
                    $"Pattern must define a '(?<{requireGroup}>...)' capture group."));
            }
        }
        catch (ArgumentException e)
        {
            issues.Add(new ValidationIssue(Error, "invalid_regex", path, $"Invalid regular expression: {e.Message}"));
        }
    }
}
