using System.Diagnostics;
using Vise.Abstractions.Vcs;
using Vise.Cli.Running;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Validation;
using Vise.Testing;
using Vise.Testing.Parsers;

namespace Vise.Cli.Init;

/// <summary>Runs a dry-run build and test command with an empty overlay to verify <c>.vise/vise.json</c> before any model call.</summary>
internal static class InitChecker
{
    private const int TailLimit = 1_500;

    public static async Task<InitReport> RunTestsAsync(
        InitReport report,
        ProjectPaths project,
        ProjectConfig? config,
        IVcs vcs,
        IReadOnlyList<string> selection,
        CancellationToken cancellationToken)
    {
        if (config?.Tests is null || HasBlockingTestOrEnvErrors(report.Issues))
        {
            var skipped = new TestCheckResult(false, "skipped", 0, 0, 0, "Fix project test and environment errors before running --check-tests.");
            return report with { Ready = false, TestCheck = skipped };
        }

        var checkRoot = Path.Combine(project.ViseDir, "cache", "init-check", Guid.NewGuid().ToString("N"));
        var resultsRoot = Path.Combine(checkRoot, "results");
        Directory.CreateDirectory(resultsRoot);
        var watch = Stopwatch.StartNew();
        try
        {
            var env = Environments.Create(project, config, vcs, checkRoot, _ => { });
            var runner = new TestRunner(config, env, resultsRoot);
            var effectiveSelection = selection.Count > 0 ? selection : runner.DefaultSelection;
            var run = await runner.RunAsync(new Dictionary<string, byte[]?>(), effectiveSelection, build: true, cancellationToken);
            watch.Stop();

            var passed = run.Outcomes.PassedCount;
            var failed = run.Outcomes.Failed.Count;
            var format = config.Tests.Results.Format;
            var ok = run.State == TestRunState.Passed;
            var reason = run.Reason;

            if (ok && format != ParserRegistry.ExitCode && passed + failed == 0)
            {
                ok = false;
                reason = $"command exited 0, but result parser '{format}' found 0 tests; verify tests.results.files and test logger flags";
            }

            string? tail = null;
            if (!ok && run.Command?.Tail is { Length: > 0 } rawTail)
            {
                tail = rawTail.Length > TailLimit ? rawTail[^TailLimit..] : rawTail;
            }

            var check = new TestCheckResult(ok, run.State.ToString().ToLowerInvariant(), passed, failed, watch.ElapsedMilliseconds, reason, tail);
            if (ok)
            {
                return report with { TestCheck = check };
            }

            var issues = report.Issues.ToList();
            issues.Add(new ValidationIssue(ConfigValidator.Error, "test_check_failed", "tests", reason));
            return report with { Ready = false, Issues = issues, TestCheck = check };
        }
        finally
        {
            try
            {
                if (Directory.Exists(checkRoot))
                {
                    Directory.Delete(checkRoot, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    private static bool HasBlockingTestOrEnvErrors(IReadOnlyList<ValidationIssue> issues) =>
        issues.Any(i => i.Severity == ConfigValidator.Error
            && (i.Path.StartsWith("tests", StringComparison.Ordinal)
                || i.Path.StartsWith("environment", StringComparison.Ordinal)
                || i.Code == "invalid_project_config"));
}
