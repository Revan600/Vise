using System.Text.Json.Nodes;
using Vise.Abstractions.Env;
using Vise.Config.Project;
using Vise.TestSupport;
using Vise.Testing.Gates;

namespace Vise.Testing.Tests;

public sealed class RunTestsToolTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class RecordingEnvironment(TempWorkspace temp) : IEnvironment
    {
        public List<string> Commands { get; } = [];

        public string Name => "recording";

        public Task<IReadOnlyList<CommandResult>> RunAsync(IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
        {
            Commands.Add(commands[^1].Command);
            var log = Path.Combine(temp.Root, $"{Commands.Count}.log");
            File.WriteAllText(log, "");
            return Task.FromResult<IReadOnlyList<CommandResult>>([new CommandResult(commands[^1].Command, 0, CommandEnd.Exited, "", log, TimeSpan.Zero)]);
        }
    }

    private TestRunner Runner(RecordingEnvironment environment, List<string> defaults) => new(
        new ProjectConfig { Tests = new TestConfig { Command = "test {selection}", Selection = new SelectionConfig(), DefaultSelection = defaults } },
        environment, Path.Combine(temp.Root, "results"));

    [Theory]
    [InlineData("{}", "default", "test smoke")]
    [InlineData("""{"tests":["A","B"]}""", "default", "test A B")]
    [InlineData("{}", null, "test ")]
    public async Task Named_tests_run_as_named_and_none_runs_the_project_default(string input, string? defaults, string expected)
    {
        var environment = new RecordingEnvironment(temp);
        var tool = new RunTestsTool(Runner(environment, defaults is null ? [] : ["smoke"]), new FakeWorkChanges());

        await tool.InvokeAsync((JsonObject)JsonNode.Parse(input)!, Token);

        Assert.Equal(expected, Assert.Single(environment.Commands));
    }

    [Fact]
    public async Task The_full_run_gate_runs_the_whole_suite_whatever_the_default()
    {
        var environment = new RecordingEnvironment(temp);
        var runner = Runner(environment, ["smoke"]);
        var gate = new FullRunGate(runner, new FakeWorkChanges(), new BaseFailures(Path.Combine(temp.Root, "base"), "b", _ => throw new InvalidOperationException()));

        await gate.CheckAsync("STATUS: done", Token);

        Assert.Equal("test ", Assert.Single(environment.Commands));
    }
}
