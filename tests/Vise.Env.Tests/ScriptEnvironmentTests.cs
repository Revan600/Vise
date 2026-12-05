using System.Text;
using Vise.Abstractions.Env;
using Vise.Env.Script;
using Vise.TestSupport;

namespace Vise.Env.Tests;

public sealed class ScriptEnvironmentTests : IDisposable
{
    private readonly TempWorkspace project = new();
    private readonly TempWorkspace state = new();

    public void Dispose()
    {
        project.Dispose();
        state.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Script => Path.Combine(AppContext.BaseDirectory, "copy_area.py");

    private ScriptEnvironment Environment(string commandLine) => new("script", commandLine, project.Root, Path.Combine(state.Root, "runs"));

    private static CommandSpec Command(string command) => new(command, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    private static string Print(string file) => OperatingSystem.IsWindows() ? $"type {file.Replace('/', '\\')}" : $"cat {file}";

    [Fact]
    public async Task The_script_applies_the_work_runs_the_commands_and_returns_result_files()
    {
        project.With("a.txt", "base").With("gone.txt", "g");
        var results = Path.Combine(state.Root, "results");
        var changes = new Dictionary<string, byte[]?> { ["a.txt"] = Encoding.UTF8.GetBytes("work"), ["gone.txt"] = null };

        var ran = await Environment($"python \"{Script}\"").RunAsync(changes,
            [Command(Print("a.txt")), Command(OperatingSystem.IsWindows() ? "if exist gone.txt (exit 1) else (echo gone)" : "test ! -e gone.txt && echo gone"),
             Command("python -c \"open(r'{results}/r.xml','w').write('<x/>')\"")],
            results, Token);

        Assert.All(ran, r => Assert.True(r.Succeeded, r.Tail));
        Assert.Contains("work", ran[0].Tail);
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(results, "r.xml")));
        Assert.Equal("base", File.ReadAllText(Path.Combine(project.Root, "a.txt")));
    }

    [Fact]
    public async Task A_script_that_fails_is_reported_as_a_failed_command()
    {
        var ran = await Environment("python -c \"import sys; print('broken', file=sys.stderr); sys.exit(3)\"")
            .RunAsync(new Dictionary<string, byte[]?>(), [Command("anything")], Path.Combine(state.Root, "results"), Token);

        var result = Assert.Single(ran);
        Assert.False(result.Succeeded);
        Assert.Contains("broken", result.Tail);
    }
}
