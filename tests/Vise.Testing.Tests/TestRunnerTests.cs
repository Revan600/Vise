using Vise.Abstractions.Env;
using Vise.Abstractions.Testing;
using Vise.Config.Project;
using Vise.TestSupport;

namespace Vise.Testing.Tests;

public sealed class TestRunnerTests : IDisposable
{
    private readonly TempWorkspace logs = new();

    public void Dispose() => logs.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Answers every command with a scripted exit code and output; records what it was asked to run.</summary>
    private sealed class FakeEnvironment(TempWorkspace logs, params (int Exit, CommandEnd End, string Output)[] answers) : IEnvironment
    {
        public List<string> Commands { get; } = [];

        /// <summary>What the commands wrote, as the environment would report it.</summary>
        public Dictionary<string, byte[]?> Wrote { get; } = [];

        public string Name => "fake";

        public Task<EnvironmentRun> RunAsync(IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
        {
            var results = new List<CommandResult>();
            foreach (var command in commands)
            {
                var (exit, end, output) = answers[Commands.Count];
                Commands.Add(command.Command);
                var log = Path.Combine(logs.Root, $"{Commands.Count}.log");
                File.WriteAllText(log, output);
                var result = new CommandResult(command.Command, exit, end, output, log, TimeSpan.Zero);
                results.Add(result);
                if (!result.Succeeded)
                {
                    break;
                }
            }

            return Task.FromResult(new EnvironmentRun(results, Wrote));
        }
    }

    private static ProjectConfig Config(bool withBuild = true) => new()
    {
        Build = withBuild ? new CommandConfig { Command = "build" } : null,
        Tests = new TestConfig
        {
            Command = "test {selection}",
            Selection = new SelectionConfig { Format = "--filter \"{items}\"", Item = "Name~{name}", Separator = "|" },
            Results = new ResultsConfig { Format = "lines" },
        },
    };

    private TestRunner Runner(ProjectConfig config, IEnvironment environment) => new(config, environment, Path.Combine(logs.Root, "results"));

    [Fact]
    public void Failure_messages_share_half_an_answer_so_one_failure_says_all_and_many_still_fit()
    {
        static TestRun Failing(int tests, int chars) =>
            new(TestRunState.Failed, new TestOutcomes([], [.. Enumerable.Range(0, tests).Select(i => new TestFailure($"T{i}", new string('v', chars)))]), null, "failed");

        var one = TestRunText.Format(Failing(1, 15_000));
        var many = TestRunText.Format(Failing(40, 2_000));

        Assert.Contains($"[FAIL] T0: {new string('v', 15_000)}\n", one, StringComparison.Ordinal);
        Assert.Contains($"[FAIL] T0: {new string('v', 666)}...\n", many, StringComparison.Ordinal);
        Assert.Contains("[10 more failures]", many, StringComparison.Ordinal);
        Assert.InRange(many.Length, 20_000, 21_000);
    }

    [Fact]
    public async Task A_command_that_fails_before_any_test_gives_its_own_last_line_as_the_reason()
    {
        var environment = new FakeEnvironment(logs, (1, CommandEnd.Exited, "sending the work\r\nRESULT: error (no test class Plan.Probe under tests/)\r\n\r\n"));
        var silent = new FakeEnvironment(logs, (1, CommandEnd.Exited, ""));

        var run = await Runner(Config(withBuild: false), environment).RunAsync(new Dictionary<string, byte[]?>(), ["Plan.Probe"], build: true, Token);
        var bare = await Runner(Config(withBuild: false), silent).RunAsync(new Dictionary<string, byte[]?>(), ["A"], build: true, Token);

        Assert.Equal(TestRunState.Error, run.State);
        Assert.Equal("the test command exited with 1 and its results name no failing test; its last line: RESULT: error (no test class Plan.Probe under tests/)",
            run.Reason);
        Assert.Equal("the test command exited with 1 and its results name no failing test", bare.Reason);
    }

    [Fact]
    public async Task Selected_tests_become_the_project_selection()
    {
        var environment = new FakeEnvironment(logs, (0, CommandEnd.Exited, ""), (0, CommandEnd.Exited, "PASS A\nPASS B\n"));

        var run = await Runner(Config(), environment).RunAsync(new Dictionary<string, byte[]?>(), ["A", "B"], build: true, Token);

        Assert.Equal(["build", "test --filter \"Name~A|Name~B\""], environment.Commands);
        Assert.Equal(TestRunState.Passed, run.State);
        Assert.Equal(2, run.Outcomes.Passed.Count);
    }

    [Theory]
    [InlineData(0, 0, TestRunState.Passed, true)]
    [InlineData(0, 1, TestRunState.Failed, true)]
    [InlineData(1, 0, TestRunState.BuildFailed, false)]
    public async Task Files_the_commands_wrote_are_taken_only_from_a_run_that_built(int buildExit, int testExit, TestRunState state, bool taken)
    {
        var environment = new FakeEnvironment(logs, (buildExit, CommandEnd.Exited, ""), (testExit, CommandEnd.Exited, testExit == 0 ? "PASS A\n" : "FAIL A\n"));
        environment.Wrote["gen/made.cs"] = [1];

        var run = await Runner(Config(), environment).RunAsync(new Dictionary<string, byte[]?>(), ["A"], build: true, Token);

        Assert.Equal(state, run.State);
        Assert.Equal(taken, run.Written.ContainsKey("gen/made.cs"));
    }

    [Fact]
    public async Task No_selection_runs_the_whole_suite()
    {
        var environment = new FakeEnvironment(logs, (0, CommandEnd.Exited, "PASS A\n"));

        await Runner(Config(withBuild: false), environment).RunAsync(new Dictionary<string, byte[]?>(), [], build: true, Token);

        Assert.Equal(["test "], environment.Commands);
    }

    [Fact]
    public async Task A_failed_build_stops_before_the_tests()
    {
        var environment = new FakeEnvironment(logs, (1, CommandEnd.Exited, "error CS1002: ; expected"));

        var run = await Runner(Config(), environment).RunAsync(new Dictionary<string, byte[]?>(), [], build: true, Token);

        Assert.Equal(TestRunState.BuildFailed, run.State);
        Assert.Single(environment.Commands);
        Assert.Contains("error CS1002", TestRunText.Format(run));
    }

    [Fact]
    public async Task Failing_tests_are_named_with_their_messages()
    {
        var environment = new FakeEnvironment(logs, (0, CommandEnd.Exited, ""), (1, CommandEnd.Exited, "PASS A\nFAIL B: expected 0.0\n"));

        var run = await Runner(Config(), environment).RunAsync(new Dictionary<string, byte[]?>(), [], build: true, Token);

        Assert.Equal(TestRunState.Failed, run.State);
        Assert.Contains("[FAIL] B: expected 0.0", TestRunText.Format(run));
    }

    [Fact]
    public async Task A_nonzero_exit_without_named_failures_is_an_error_not_a_pass()
    {
        var environment = new FakeEnvironment(logs, (0, CommandEnd.Exited, ""), (2, CommandEnd.Exited, "collection error"));

        var run = await Runner(Config(), environment).RunAsync(new Dictionary<string, byte[]?>(), [], build: true, Token);

        Assert.Equal(TestRunState.Error, run.State);
    }

    [Fact]
    public async Task A_stalled_test_command_is_an_error()
    {
        var environment = new FakeEnvironment(logs, (0, CommandEnd.Exited, ""), (-1, CommandEnd.Stalled, "waiting"));

        var run = await Runner(Config(), environment).RunAsync(new Dictionary<string, byte[]?>(), [], build: true, Token);

        Assert.Equal(TestRunState.Error, run.State);
        Assert.Contains("printed nothing", run.Reason);
    }

    [Fact]
    public async Task Without_a_test_command_the_run_says_so()
    {
        var run = await Runner(new ProjectConfig(), new FakeEnvironment(logs)).RunAsync(new Dictionary<string, byte[]?>(), [], build: true, Token);

        Assert.Equal(TestRunState.Error, run.State);
        Assert.Contains("no test command", run.Reason);
    }
}
