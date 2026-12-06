using System.CommandLine;
using Vise.Bench.Review;
using Vise.Cli.Running;
using Vise.Config.Paths;

namespace Vise.Cli.Commands;

/// <summary>
/// <c>vise bench</c>: the project's reviewer bench (<c>review</c>, <c>score</c>) and A/B runs of implementers (<c>ab</c>,
/// <c>metrics</c>, <c>blind</c>). Runs are kept under <c>.vise/cache/bench/&lt;label&gt;</c>.
/// </summary>
internal static class BenchCommand
{
    public static Command Create()
    {
        var command = new Command("bench", "Measure reviewers and implementers on the project's own bench.");
        command.Subcommands.Add(Review());
        command.Subcommands.Add(Score());
        command.Subcommands.Add(Ab());
        command.Subcommands.Add(Metrics());
        command.Subcommands.Add(Blind());
        return command;
    }

    private static Option<string> Label() => new("--label") { Description = "Name of the A/B (a folder under .vise/cache/bench).", Required = true };

    private static Command Ab()
    {
        var plan = new Option<FileInfo>("--plan") { Description = "The A/B plan: tasks, arms and repeats.", Required = true };
        var label = Label();
        var parallel = new Option<int>("--parallel") { Description = "Runs at once.", DefaultValueFactory = _ => 2 };
        var workspace = CommonOptions.Workspace();
        var command = new Command("ab", "Run every task of the plan on every arm, each in a workspace of its own, then print the numbers.")
            { plan, label, parallel, workspace };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(async () =>
        {
            Console.Write(await BenchAb.RunAsync(new ProjectPaths(result.WorkspaceOrCurrent(workspace).FullName), result.GetValue(plan)!,
                result.GetValue(label)!, result.GetValue(parallel), Console.WriteLine, cancellationToken));
            return 0;
        }));
        return command;
    }

    private static Command Metrics()
    {
        var label = Label();
        var workspace = CommonOptions.Workspace();
        var command = new Command("metrics", "The numbers of an A/B from its journals: steps, calls a step, first edit, tests, cost, time.") { label, workspace };
        command.SetAction((result, _) => CommandErrors.GuardAsync(() =>
        {
            Console.Write(BenchAb.Metrics(new ProjectPaths(result.WorkspaceOrCurrent(workspace).FullName), result.GetValue(label)!));
            return Task.FromResult(0);
        }));
        return command;
    }

    private static Command Blind()
    {
        var label = Label();
        var workspace = CommonOptions.Workspace();
        var command = new Command("blind", "Write the blind grading pack of an A/B: diffs, reports and tests under random ids, the key apart.") { label, workspace };
        command.SetAction((result, _) => CommandErrors.GuardAsync(() =>
        {
            var grading = BenchAb.Blind(new ProjectPaths(result.WorkspaceOrCurrent(workspace).FullName), result.GetValue(label)!, Random.Shared);
            Console.WriteLine($"BLIND PACK: {grading} (the key is in {Path.Combine(Path.GetDirectoryName(grading)!, Vise.Bench.Ab.BlindPack.KeyFolder)})");
            return Task.FromResult(0);
        }));
        return command;
    }

    private static Command Review()
    {
        var label = new Option<string>("--label") { Description = "Name of this bench run (a folder under .vise/cache/bench).", Required = true };
        var provider = new Option<string>("--provider") { Description = "The reviewer's provider, from providers.json.", Required = true };
        var entries = new Option<string?>("--entries") { Description = "Only these entries, comma-separated." };
        var runs = new Option<int>("--runs") { Description = "Repeats; each is its own label <label>-r<n> when more than one.", DefaultValueFactory = _ => 1 };
        var parallel = new Option<int>("--parallel") { Description = "Reviews at once.", DefaultValueFactory = _ => 2 };
        var prompt = new Option<FileInfo?>("--review-prompt") { Description = "A variant of .vise/review.md to review with." };
        var workspace = CommonOptions.Workspace();
        var command = new Command("review", "Review every bench entry blind with one provider, then score the reviews.")
            { label, provider, entries, runs, parallel, prompt, workspace };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(async () =>
        {
            var text = await BenchReview.RunAsync(new ProjectPaths(result.WorkspaceOrCurrent(workspace).FullName), result.GetValue(label)!,
                result.GetValue(provider)!, (result.GetValue(entries) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), result.GetValue(runs),
                result.GetValue(parallel), result.GetValue(prompt), Console.WriteLine, cancellationToken);
            Console.Write(text);
            return 0;
        }));
        return command;
    }

    private static Command Score()
    {
        var labels = new Argument<string>("labels") { Description = "Bench labels, comma-separated." };
        var workspace = CommonOptions.Workspace();
        var dir = new Option<DirectoryInfo?>("--dir") { Description = "Where the label folders are; default .vise/cache/bench." };
        var entries = new Option<FileInfo?>("--entries") { Description = "The entries; default .vise/bench/entries.json." };
        var provider = new Option<string?>("--provider") { Description = "Score only this provider." };
        var show = new Option<bool>("--show") { Description = "Print every finding, not only the hits." };
        var command = new Command("score", "Score bench runs: must-finds found, right work flagged, other findings, cost.")
            { labels, workspace, dir, entries, provider, show };
        command.SetAction((result, _) => CommandErrors.GuardAsync(() =>
        {
            var project = new ProjectPaths(result.WorkspaceOrCurrent(workspace).FullName);
            var root = result.GetValue(dir)?.FullName ?? BenchReview.Paths.RunsRoot(project);
            var list = BenchEntries.Load(result.GetValue(entries)?.FullName ?? BenchReview.Paths.EntriesFile(project));
            var (text, _) = ReviewScore.Score(root, result.GetValue(labels)!.Split(',', StringSplitOptions.RemoveEmptyEntries), list,
                result.GetValue(provider), result.GetValue(show));
            Console.Write(text);
            return Task.FromResult(0);
        }));
        return command;
    }
}
