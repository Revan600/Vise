using System.Text;

namespace Vise.Bench.Ab;

/// <summary>What a grader may see of one run: nothing that names its arm.</summary>
/// <param name="Tests">Its test runs and what the gates said of them.</param>
public sealed record BlindRun(string Zone, string Diff, string Final, string Tests);

/// <summary>
/// The blind grading pack of an A/B: every run under a random id <c>R&lt;nnn&gt;</c> with its diff, its final report and its
/// tests - no cost, no provider, no zone. The key goes to a folder of its own that the grader is not given.
/// </summary>
public static class BlindPack
{
    public const string GradingFolder = "grading-blind";
    public const string KeyFolder = "key-not-for-grader";

    /// <returns>The grading folder.</returns>
    public static string Write(string folder, IReadOnlyList<BlindRun> runs, Random random)
    {
        if (runs.Count > 900)
        {
            throw new InvalidOperationException("a blind pack holds at most 900 runs");
        }

        var grading = Path.Combine(folder, GradingFolder);
        var keys = Path.Combine(folder, KeyFolder);
        foreach (var dir in new[] { grading, keys })
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }

            Directory.CreateDirectory(dir);
        }

        var ids = Enumerable.Range(100, 900).OrderBy(_ => random.Next()).Take(runs.Count).ToList();
        var key = new StringBuilder("# Key of the blind grading pack (not for the grader)\n\n| blind id | run |\n|---|---|\n");
        foreach (var (run, id) in runs.Zip(ids).OrderBy(p => p.Second))
        {
            File.WriteAllText(Path.Combine(grading, $"R{id}.diff"), run.Diff);
            File.WriteAllText(Path.Combine(grading, $"R{id}.final.md"), run.Final);
            File.WriteAllText(Path.Combine(grading, $"R{id}.tests.txt"), run.Tests);
            key.Append($"| R{id} | {run.Zone} |\n");
        }

        File.WriteAllText(Path.Combine(keys, "key.md"), key.ToString());
        return grading;
    }

    /// <summary>
    /// A run's tests as its journal tells them: each <c>run_tests</c> call, each gate's verdict, and the files changed
    /// after the last <c>run_tests</c> - what no test run of the model saw.
    /// </summary>
    public static string Tests(IEnumerable<System.Text.Json.Nodes.JsonObject> events)
    {
        var lines = new List<string>();
        var after = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            switch (e["type"]?.ToString())
            {
                case "tool_call" when e["tool"]?.ToString() == "run_tests":
                    lines.Add("run_tests " + Cut(e["input"]?.ToString() ?? "", 900));
                    after.Clear();
                    break;
                case "tool_call" when e["tool"]?.ToString() is "edit" or "write" or "replace_in_files" or "delete" or "rename" or "restore":
                    after.Add(Touched(e["input"]?.ToString()));
                    break;
                case "gate":
                    lines.Add($"gate {e["gate"]}: {(e["passed"]?.GetValue<bool>() == true ? "passed" : "refused")}");
                    lines.AddRange((e["feedback"]?.ToString() ?? "").Split('\n').Where(l => l.Length > 0).Take(14).Select(l => "    " + Cut(l, 220)));
                    break;
            }
        }

        lines.Add("CHANGED AFTER THE LAST RUN_TESTS: " + (after.Count > 0 ? string.Join(", ", after) : "nothing"));
        return string.Join('\n', lines) + "\n";
    }

    // A tool's input is JSON text; its path, file or glob names what it touched.
    private static string Touched(string? input)
    {
        try
        {
            var json = input is null ? null : System.Text.Json.Nodes.JsonNode.Parse(input);
            return (json?["path"] ?? json?["glob"] ?? json?["from"])?.ToString() ?? "?";
        }
        catch (System.Text.Json.JsonException)
        {
            return "?";
        }
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];
}
