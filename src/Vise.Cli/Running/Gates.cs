using Vise.Abstractions.Agent;
using Vise.Abstractions.Work;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Testing;
using Vise.Testing.Gates;

namespace Vise.Cli.Running;

/// <summary>The gates a project's configuration lists, in its order.</summary>
internal static class Gates
{
    private const string DoNotTouch = "do-not-touch";

    /// <param name="review">The review gate, or null when there is no reviewer: a listed review is then skipped and the run ends unreviewed.</param>
    /// <param name="doNotTouch">The check of what the brief says not to touch, or null without a brief.</param>
    public static IReadOnlyList<IDoneGate> Create(
        ProjectPaths project, ProjectConfig config, TestRunner? runner, IWorkChanges work, string baseKey, Review.ReviewGate? review = null,
        Review.DoNotTouchGate? doNotTouch = null, TestRunMemory? testRuns = null, AssertionChanges? assertions = null) =>
        Create(project, config, runner, work, _ => Task.FromResult(baseKey), review, doNotTouch, testRuns, assertions);

    public static IReadOnlyList<IDoneGate> Create(
        ProjectPaths project, ProjectConfig config, TestRunner? runner, IWorkChanges work, Func<CancellationToken, Task<string>> baseKey, Review.ReviewGate? review = null,
        Review.DoNotTouchGate? doNotTouch = null, TestRunMemory? testRuns = null, AssertionChanges? assertions = null)
    {
        var gates = new List<IDoneGate>();
        foreach (var name in config.Gates)
        {
            switch (name)
            {
                case "full-run" when runner is not null:
                    var baseFailures = new BaseFailures(Path.Combine(project.ViseDir, "cache", "base-failures"), baseKey,
                        ct => runner.RunAsync(new Dictionary<string, byte[]?>(), [], build: true, ct));
                    gates.Add(new FullRunGate(runner, work, baseFailures, testRuns));
                    break;
                case "full-run":
                    break;
                case TestChangesGate.GateName when config.Tests is { } tests:
                    gates.Add(assertions is null ? new TestChangesGate(work, tests) : new TestChangesGate(assertions));
                    break;
                case TestChangesGate.GateName:
                    break;
                case RedTestsGate.GateName when testRuns is not null:
                    gates.Add(new RedTestsGate(work, testRuns));
                    break;
                case RedTestsGate.GateName:
                    break;
                case DoNotTouch when doNotTouch is not null:
                    gates.Add(doNotTouch);
                    break;
                case DoNotTouch:
                    break;
                case Reviews.GateName when review is not null:
                    gates.Add(review);
                    break;
                case Reviews.GateName:
                    break;
                default:
                    throw new ConfigException($"unknown gate '{name}' in .vise/vise.json; known: full-run, {TestChangesGate.GateName}, {RedTestsGate.GateName}, {DoNotTouch}, {Reviews.GateName}");
            }
        }

        return gates;
    }
}
