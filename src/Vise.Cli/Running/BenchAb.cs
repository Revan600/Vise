using System.Text.Json.Nodes;
using Vise.Bench;
using Vise.Bench.Ab;
using Vise.Config.Paths;
using Vise.Events.Runs;

namespace Vise.Cli.Running;

/// <summary>
/// An A/B of implementers: every cell of the plan a real <c>vise run</c> in a workspace of its own (a clone at the task's
/// base with the project's <c>.vise</c> and the arm's changes), then the numbers from the journals and, when asked, the
/// blind grading pack.
/// </summary>
internal static class BenchAb
{
    private const string CellsFile = "ab-cells.tsv";

    public static async Task<string> RunAsync(
        ProjectPaths project, FileInfo planFile, string label, int parallel, Action<string> progress, CancellationToken cancellationToken)
    {
        var plan = AbPlan.Load(planFile.FullName);
        var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
        var folder = Folder(project, label);
        Directory.CreateDirectory(folder);
        var cells = plan.Cells.ToList();
        await File.WriteAllLinesAsync(Path.Combine(folder, CellsFile), cells.Select(c => $"{c.Zone}\t{c.Arm.Name}\t{c.Task.Name}"), cancellationToken);

        var projectConfig = File.Exists(Path.Combine(project.ViseDir, "vise.json"))
            ? JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(project.ViseDir, "vise.json"), cancellationToken)) as JsonObject ?? []
            : [];
        using var gate = new SemaphoreSlim(Math.Max(1, parallel));
        await Task.WhenAll(cells.Select(async cell =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var work = Path.Combine(folder, cell.Zone);
                BenchReview.Paths.DeleteTree(work);
                var revision = await vcs.ResolveAsync(cell.Task.Base, cancellationToken);
                await vcs.CloneAsync(revision, work, cancellationToken);
                var clone = new ProjectPaths(work);
                Directory.CreateDirectory(clone.ViseDir);
                foreach (var file in Directory.EnumerateFiles(project.ViseDir))
                {
                    File.Copy(file, Path.Combine(clone.ViseDir, Path.GetFileName(file)), overwrite: true);
                }

                foreach (var (name, variant) in cell.Arm.Files)
                {
                    File.Copy(variant, Path.Combine(clone.ViseDir, name), overwrite: true);
                }

                await File.WriteAllTextAsync(Path.Combine(clone.ViseDir, "vise.json"),
                    AbPlan.Merge(projectConfig, cell.Arm.Config).ToJsonString(), cancellationToken);
                var exit = await ImplementRun.RunAsync(new ImplementRequest(cell.Zone, new FileInfo(cell.Task.Brief), cell.Arm.Provider,
                    new DirectoryInfo(work), revision, cell.Arm.ReviewProvider), cancellationToken);
                progress($"{cell.Zone}: exit {exit}");
            }
            finally
            {
                gate.Release();
            }
        }));

        return Metrics(project, label);
    }

    public static string Metrics(ProjectPaths project, string label) =>
        AbReport.Table([.. Cells(project, label)
            .Select(c => (c, Journal: JournalStats.Latest(SessionDir(project, label, c.Zone))))
            .Where(x => x.Journal is not null)
            .Select(x => new AbRun(x.c.Zone, x.c.Arm, JournalStats.Of(x.Journal!)))]);

    /// <returns>The grading folder.</returns>
    public static string Blind(ProjectPaths project, string label, Random random)
    {
        var runs = new List<BlindRun>();
        foreach (var (zone, _) in Cells(project, label))
        {
            var sessionDir = SessionDir(project, label, zone);
            if (JournalStats.Latest(sessionDir) is not { } journal)
            {
                continue;
            }

            var session = WorkSessions.Open(new ProjectPaths(Path.Combine(Folder(project, label), zone)), sessionDir);
            runs.Add(new BlindRun(zone, session.Diff(), JournalStats.Of(journal).Final ?? "", BlindPack.Tests(Journals.All(journal))));
        }

        return BlindPack.Write(Folder(project, label), runs, random);
    }

    private static string Folder(ProjectPaths project, string label) => Path.Combine(BenchReview.Paths.RunsRoot(project), label, "ab");

    private static string SessionDir(ProjectPaths project, string label, string zone) =>
        new ProjectPaths(Path.Combine(Folder(project, label), zone)).SessionDir(zone);

    private static IEnumerable<(string Zone, string Arm)> Cells(ProjectPaths project, string label)
    {
        var file = Path.Combine(Folder(project, label), CellsFile);
        if (!File.Exists(file))
        {
            throw new Config.ConfigException($"no A/B under the label '{label}' ({file})");
        }

        return File.ReadAllLines(file).Select(l => l.Split('\t')).Where(p => p.Length >= 2).Select(p => (p[0], p[1]));
    }
}
