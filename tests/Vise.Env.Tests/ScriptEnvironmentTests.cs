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

    private static string Script => Fixture("copy_area.py");

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, name);

    private ScriptEnvironment Environment(string commandLine) => new("docker", commandLine, project.Root, "zone-7", Path.Combine(state.Root, "runs"));

    private static CommandSpec Command(string command) => new(command, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    private static string Print(string file) => OperatingSystem.IsWindows() ? $"type {file.Replace('/', '\\')}" : $"cat {file}";

    [Fact]
    public async Task The_script_applies_the_work_runs_the_commands_and_returns_result_files()
    {
        project.With("a.txt", "base").With("gone.txt", "g");
        var results = Path.Combine(state.Root, "results");
        var changes = new Dictionary<string, byte[]?> { ["a.txt"] = Encoding.UTF8.GetBytes("work"), ["gone.txt"] = null };

        var ran = (await Environment($"{LocalPython.Require(Assert.Skip)} \"{Script}\"").RunAsync(changes,
            [Command(Print("a.txt")), Command(OperatingSystem.IsWindows() ? "if exist gone.txt (exit 1) else (echo gone)" : "test ! -e gone.txt && echo gone"),
             Command($"{LocalPython.Require(Assert.Skip)} -c \"open(r'{{results}}/r.xml','w').write('<x/>')\"")],
            results, Token)).Commands;

        Assert.All(ran, r => Assert.True(r.Succeeded, r.Tail));
        Assert.Contains("work", ran[0].Tail);
        Assert.Equal("<x/>", File.ReadAllText(Path.Combine(results, "r.xml")));
        Assert.Equal("base", File.ReadAllText(Path.Combine(project.Root, "a.txt")));
    }

    [Fact]
    public async Task A_script_that_reads_nothing_and_exits_does_not_break_the_run()
    {
        var large = Enumerable.Range(0, 200).Select(i => Command(new string('x', 2000) + i)).ToList();

        var ran = (await Environment($"{LocalPython.Require(Assert.Skip)} -c \"import sys; sys.exit(4)\"")
            .RunAsync(new Dictionary<string, byte[]?>(), large, Path.Combine(state.Root, "results"), Token)).Commands;

        Assert.Equal(4, Assert.Single(ran).ExitCode);
    }

    [Fact]
    public async Task A_value_with_a_shell_character_is_never_put_into_the_command_line()
    {
        var environment = new ScriptEnvironment("a&calc", $"{LocalPython.Require(Assert.Skip)} -c \"print({{environment}})\"", project.Root, "zone-7", Path.Combine(state.Root, "runs"));

        var ran = (await environment.RunAsync(new Dictionary<string, byte[]?>(), [Command("x")], Path.Combine(state.Root, "results"), Token)).Commands;

        var result = Assert.Single(ran);
        Assert.False(result.Succeeded);
        Assert.Contains("{environment} would put 'a&calc' into the command line", result.Tail);
    }

    [Fact]
    public async Task A_change_out_of_the_area_is_refused_before_anything_runs()
    {
        var changes = new Dictionary<string, byte[]?> { ["../escape.txt"] = [1] };

        await Assert.ThrowsAsync<ArgumentException>(() => Environment($"{LocalPython.Require(Assert.Skip)} \"{Script}\"").RunAsync(changes, [Command("x")], Path.Combine(state.Root, "results"), Token));
        Assert.False(File.Exists(Path.Combine(state.Root, "runs", "escape.txt")));
    }

    [Fact]
    public async Task A_script_that_fails_is_reported_as_a_failed_command()
    {
        var ran = (await Environment($"{LocalPython.Require(Assert.Skip)} -c \"import sys; print('broken', file=sys.stderr); sys.exit(3)\"")
            .RunAsync(new Dictionary<string, byte[]?>(), [Command("anything")], Path.Combine(state.Root, "results"), Token)).Commands;

        var result = Assert.Single(ran);
        Assert.False(result.Succeeded);
        Assert.Contains("broken", result.Tail);
    }

    [Fact]
    public async Task The_command_line_gets_this_run_s_values_and_the_request_names_the_session()
    {
        var results = Path.Combine(state.Root, "results");

        var ran = (await Environment($"{LocalPython.Require(Assert.Skip)} \"{Fixture("echo_args.py")}\" {{session}} {{environment}} \"{{results}}\"")
            .RunAsync(new Dictionary<string, byte[]?>(), [Command("anything")], results, Token)).Commands;

        Assert.Equal($"zone-7 docker {results} | zone-7 docker", Assert.Single(ran).Tail);
    }

    [Theory]
    [InlineData("run.sh {session} {sesion}", "{sesion}")]
    [InlineData("run.sh ${HOME} {run} {changes} {project}", null)]
    public void Unknown_placeholders_are_named(string commandLine, string? unknown) =>
        Assert.Equal(unknown is null ? [] : [unknown], ScriptEnvironment.UnknownPlaceholders(commandLine));
}
