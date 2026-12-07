using System.Text;
using System.Text.Json;
using Vise.Abstractions.Vcs;
using Vise.Cli.Running;
using Vise.CodeIntel.Languages;
using Vise.Config;
using Vise.Config.Init;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Providers;
using Vise.Config.Validation;

namespace Vise.Cli.Init;

/// <summary>Inspects project and machine readiness for <c>vise init</c>, without reading or exposing API keys.</summary>
internal static class InitInspector
{
    public static (InitReport Report, ProjectConfig? Config) Inspect(
        ProjectPaths project, IVcs vcs, UserPaths user, Func<string, string?> environment)
    {
        var (catalog, providerIssues) = ConfigValidator.ValidateProviders(user, environment);
        var keys = new ApiKeyResolver(user, environment);
        var (config, projectIssues) = ConfigValidator.ValidateProject(project, catalog, keys);

        var issues = new List<ValidationIssue>(projectIssues.Count + providerIssues.Count + 2);
        issues.AddRange(projectIssues);
        issues.AddRange(providerIssues);

        var languages = InspectLanguages(project, issues);
        if (config is not null && !issues.Any(i => i.Severity == ConfigValidator.Error && i.Path.StartsWith("environment", StringComparison.Ordinal)))
        {
            ValidateEnvironmentWiring(project, config, vcs, issues);
        }

        var providers = SummarizeProviders(catalog, keys);
        var detected = ProjectPresets.Detect(project.Root);
        var ready = !issues.Any(i => i.Severity == ConfigValidator.Error);
        var nextSteps = BuildNextSteps(ready, detected, providers, issues);
        var projectConfigPath = Path.Combine(project.ViseDir, ProjectConfigLoader.FileName);

        var report = new InitReport(
            Ready: ready,
            Workspace: project.Root,
            ViseDir: project.ViseDir,
            Vcs: vcs.Name,
            ProjectConfigPath: projectConfigPath,
            ProjectConfigExists: File.Exists(projectConfigPath),
            ProvidersPath: user.ProvidersFile,
            ProvidersExists: File.Exists(user.ProvidersFile),
            DetectedPresets: detected,
            AvailablePresets: ProjectPresets.Names,
            ResultFormats: ConfigValidator.ResultFormats,
            Languages: languages,
            Providers: providers,
            Issues: issues,
            NextSteps: nextSteps);

        return (report, config);
    }

    public static ProviderSummary Summarize(ProviderSettings provider, ApiKeyResolver keys)
    {
        var hasKey = false;
        try
        {
            _ = keys.Resolve(provider);
            hasKey = true;
        }
        catch (ConfigException)
        {
        }

        return new ProviderSummary(
            provider.Name,
            ToCamel(provider.Api.ToString()),
            provider.Model,
            ToCamel(provider.Thinking.ToString()),
            provider.Effort,
            provider.Enabled,
            provider.ReviewOnly,
            hasKey);
    }

    public static string FormatJson(InitReport report) =>
        JsonSerializer.Serialize(report, InitJsonContext.Default.InitReport);

    public static string FormatText(InitReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{report.ViseDir} ready; {string.Join(", ", ProjectPaths.Untracked)} kept out of {report.Vcs}");
        sb.AppendLine($"status: {(report.Ready ? "ready" : "needs setup")}");
        if (report.DetectedPresets.Count > 0 && !report.ProjectConfigExists)
        {
            sb.AppendLine($"detected presets: {string.Join(", ", report.DetectedPresets)}");
        }

        if (report.Providers.Count > 0)
        {
            var names = report.Providers.Select(p => $"{p.Name}({p.Model}{(p.HasKey ? "" : ", no key")})");
            sb.AppendLine($"providers: {string.Join(", ", names)}");
        }

        foreach (var issue in report.Issues)
        {
            sb.AppendLine($"[{issue.Severity}] {issue.Path}: {issue.Message}");
        }

        if (report.TestCheck is { } check)
        {
            sb.AppendLine($"test check: {(check.Ok ? "ok" : "fail")} ({check.State}, passed={check.Passed}, failed={check.Failed}, skipped={check.Skipped}, {check.DurationMs}ms) - {check.Reason}");
        }

        if (report.NextSteps.Count > 0)
        {
            sb.AppendLine("next:");
            foreach (var step in report.NextSteps)
            {
                sb.AppendLine($"  {step}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static IReadOnlyList<string> InspectLanguages(ProjectPaths project, List<ValidationIssue> issues)
    {
        try
        {
            return [.. LanguageCatalog.Load(Path.Combine(project.ViseDir, "languages")).Languages.Select(l => l.Name)];
        }
        catch (Exception e) when (e is InvalidDataException or ConfigException)
        {
            issues.Add(new ValidationIssue(ConfigValidator.Error, "invalid_language", ".vise/languages", e.Message));
            return [.. LanguageCatalog.BuiltIn().Languages.Select(l => l.Name)];
        }
    }

    private static void ValidateEnvironmentWiring(ProjectPaths project, ProjectConfig config, IVcs vcs, List<ValidationIssue> issues)
    {
        try
        {
            var probeDir = Path.Combine(project.ViseDir, "cache", "init-check");
            _ = Environments.Create(project, config, vcs, probeDir, _ => { });
        }
        catch (ConfigException e)
        {
            issues.Add(new ValidationIssue(ConfigValidator.Error, "invalid_environment", $"environments.{config.Environment}", e.Message));
        }
    }

    private static IReadOnlyList<ProviderSummary> SummarizeProviders(ProviderCatalog? catalog, ApiKeyResolver keys) =>
        catalog is null ? [] : [.. catalog.Providers.Select(p => Summarize(p, keys))];

    private static List<string> BuildNextSteps(
        bool ready,
        IReadOnlyList<string> detected,
        IReadOnlyList<ProviderSummary> providers,
        List<ValidationIssue> issues)
    {
        var steps = new List<string>();
        if (ready)
        {
            var pick = providers.FirstOrDefault(p => p.Enabled && !p.ReviewOnly && p.HasKey)?.Name ?? "<provider>";
            steps.Add($"vise run --zone <zone> --brief <brief.md> --provider {pick}");
            return steps;
        }

        foreach (var issue in issues.Where(i => i.Severity == ConfigValidator.Error))
        {
            var fix = issue.Code == "missing_tests" && detected.Count > 0
                ? $"vise init --preset {detected[0]}"
                : issue.Fix;
            if (fix is { Length: > 0 } && !steps.Contains(fix, StringComparer.Ordinal))
            {
                steps.Add(fix);
            }
        }

        steps.Add("vise init --check --json");
        return steps;
    }

    private static string ToCamel(string value) =>
        value.Length == 0 ? value : char.ToLowerInvariant(value[0]) + value[1..];
}
