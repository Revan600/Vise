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
    /// <param name="review">The review gate, or null when there is no reviewer: a listed review is then skipped and the run ends unreviewed.</param>
    public static IReadOnlyList<IDoneGate> Create(
        ProjectPaths project, ProjectConfig config, TestRunner? runner, IWorkChanges work, string baseKey, Review.ReviewGate? review = null)
    {
        var gates = new List<IDoneGate>();
        foreach (var name in config.Gates)
        {
            switch (name)
            {
                case "full-run" when runner is not null:
                    var baseFailures = new BaseFailures(Path.Combine(project.ViseDir, "cache", "base-failures"), baseKey,
                        ct => runner.RunAsync(new Dictionary<string, byte[]?>(), [], build: true, ct));
                    gates.Add(new FullRunGate(runner, work, baseFailures));
                    break;
                case "full-run":
                    break;
                case "test-changes" when config.Tests is { } tests:
                    gates.Add(new TestChangesGate(work, tests.Files, tests.AssertionPattern));
                    break;
                case "test-changes":
                    break;
                case Reviews.GateName when review is not null:
                    gates.Add(review);
                    break;
                case Reviews.GateName:
                    break;
                default:
                    throw new ConfigException($"unknown gate '{name}' in .vise/vise.json; known: full-run, test-changes, {Reviews.GateName}");
            }
        }

        return gates;
    }
}
