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

        public Task<EnvironmentRun> RunAsync(IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
        {
            Commands.Add(commands[^1].Command);
            var log = Path.Combine(temp.Root, $"{Commands.Count}.log");
            File.WriteAllText(log, "");
            return Task.FromResult(EnvironmentRun.Of([new CommandResult(commands[^1].Command, 0, CommandEnd.Exited, "", log, TimeSpan.Zero)]));
        }
    }

    private TestRunner Runner(RecordingEnvironment environment, List<string> defaults, string names = SelectionConfig.AnyNames) => new(
        new ProjectConfig { Tests = new TestConfig { Command = "test {selection}", Selection = new SelectionConfig { Names = names }, DefaultSelection = defaults } },
        environment, Path.Combine(temp.Root, "results"));

    [Fact]
    public void The_names_it_takes_are_described_as_the_project_runner_selects_them()
    {
        static string Described(RunTestsTool tool) => tool.Schema.InputSchema["properties"]!["tests"]!["description"]!.GetValue<string>();
        var environment = new RecordingEnvironment(temp);

        Assert.Equal("Test or class names, as the project's runner selects them.", Described(new RunTestsTool(Runner(environment, []), new FakeWorkChanges())));
        Assert.Equal("Test class names: the project's runner runs whole classes, so to run one test name its class.",
            Described(new RunTestsTool(Runner(environment, [], SelectionConfig.ClassNames), new FakeWorkChanges())));
    }

    [Fact]
    public async Task Output_the_results_do_not_keep_comes_back_with_the_way_that_works()
    {
        var tool = new RunTestsTool(Runner(new RecordingEnvironment(temp), []), new FakeWorkChanges());

        var result = await tool.InvokeAsync(new JsonObject { ["tests"] = new JsonArray("Plan"), ["output"] = true }, Token);

        Assert.EndsWith("--- what the passing tests wrote\n[the passing tests of the named classes wrote nothing the results keep; to read a value, "
            + "make a test fail with it in the assertion message, which comes back with the failure]\n", result.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Where_the_runner_takes_only_classes_a_name_that_is_not_one_is_answered_before_anything_builds()
    {
        static string? Refusal(string name) => name.Contains('.') ? $"{name} is a test of {name[..name.IndexOf('.')]}" : null;
        var classesOnly = new RecordingEnvironment(temp);
        var any = new RecordingEnvironment(temp);

        var refused = await new RunTestsTool(Runner(classesOnly, [], SelectionConfig.ClassNames), new FakeWorkChanges(), refusal: Refusal)
            .InvokeAsync(new JsonObject { ["tests"] = new JsonArray("Plan", "Plan.Probe") }, Token);
        var taken = await new RunTestsTool(Runner(classesOnly, [], SelectionConfig.ClassNames), new FakeWorkChanges(), refusal: Refusal)
            .InvokeAsync(new JsonObject { ["tests"] = new JsonArray("Plan") }, Token);
        await new RunTestsTool(Runner(any, []), new FakeWorkChanges(), refusal: Refusal).InvokeAsync(new JsonObject { ["tests"] = new JsonArray("Plan.Probe") }, Token);

        Assert.True(refused.IsError);
        Assert.Equal("RESULT: not run - the project's runner runs whole test classes: Plan.Probe is a test of Plan\n", refused.Content);
        Assert.Equal(["test Plan"], classesOnly.Commands);
        Assert.False(taken.IsError);
        Assert.Equal(["test Plan.Probe"], any.Commands);
    }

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

    [Theory]
    [InlineData("A; rm -rf ~")]
    [InlineData("A && curl x")]
    [InlineData("$(whoami)")]
    [InlineData("A`id`")]
    [InlineData("A|tee x")]
    [InlineData("-A")]
    [InlineData("A > out")]
    [InlineData("A\n")]
    [InlineData("A\nsh p.sh")]
    [InlineData("A\r")]
    public async Task A_test_name_with_shell_characters_runs_nothing(string name)
    {
        var environment = new RecordingEnvironment(temp);
        var tool = new RunTestsTool(Runner(environment, []), new FakeWorkChanges());

        var outcome = await tool.InvokeAsync(new JsonObject { ["tests"] = new JsonArray(name) }, Token);

        Assert.True(outcome.IsError);
        Assert.Contains("refused", outcome.Content);
        Assert.Empty(environment.Commands);
    }

    [Theory]
    [InlineData("Shop.Tests.CartTests.Total")]
    [InlineData("tests/test_cart.py::test_total[10-0.1]")]
    [InlineData("CartTests#total")]
    [InlineData("Cart*")]
    public async Task Ordinary_test_names_and_filters_pass(string name)
    {
        var environment = new RecordingEnvironment(temp);
        var tool = new RunTestsTool(Runner(environment, []), new FakeWorkChanges());

        await tool.InvokeAsync(new JsonObject { ["tests"] = new JsonArray(name) }, Token);

        Assert.Equal($"test {name}", Assert.Single(environment.Commands));
    }

    [Fact]
    public void Output_shows_what_the_passing_tests_of_the_named_classes_wrote()
    {
        var outcomes = new Vise.Abstractions.Testing.TestOutcomes(["Shop.CartTests.Total", "Shop.CartTests.Empty", "Shop.TaxTests.Rate"],
            [new Vise.Abstractions.Testing.TestFailure("Shop.CartTests.Broken", "x")])
        {
            Output = new Dictionary<string, string>
            {
                ["Shop.CartTests.Total"] = "total 12\nrate 0.1",
                ["Shop.CartTests.Broken"] = "never shown",
                ["Shop.TaxTests.Rate"] = "not named",
            },
        };
        var run = new TestRun(TestRunState.Failed, outcomes, null, "1 test(s) failed");

        Assert.Equal("Shop.CartTests.Total: total 12\nShop.CartTests.Total: rate 0.1\n", TestRunText.Written(run, ["CartTests"], 80));
        Assert.Equal("Shop.CartTests.Total: total 12\n[output cut at 1 lines]\n", TestRunText.Written(run, ["CartTests"], 1));
    }

    [Theory]
    [InlineData("Total")]
    [InlineData("Shop.CartTests.Total")]
    [InlineData("Cart*")]
    [InlineData("TestCart")]
    [InlineData("tests/test_cart.py")]
    [InlineData("CartSpec")]
    public void Output_names_a_case_with_arguments_a_wildcard_or_another_runners_separator(string name)
    {
        string[] tests = ["Shop.CartTests.Total(n: 1)", "tests/test_cart.py::TestCart::test_total[1]", "CartSpec#total"];
        var outcomes = new Vise.Abstractions.Testing.TestOutcomes(tests, [])
        {
            Output = tests.Append("Shop.CartTests.Skipped").ToDictionary(t => t, _ => "wrote"),
        };

        var text = TestRunText.Written(new TestRun(TestRunState.Passed, outcomes, null, "passed"), [name], 80);

        Assert.Contains(": wrote", text);
        Assert.DoesNotContain("Skipped", text);
        Assert.DoesNotContain("Shop.TaxTests", text);
    }

    [Theory]
    [InlineData("Tot")]
    [InlineData("CartTest")]
    [InlineData("test_tot")]
    public void Output_does_not_take_part_of_a_name_for_the_name(string name)
    {
        var outcomes = new Vise.Abstractions.Testing.TestOutcomes(["Shop.CartTests.Total(n: 1)", "tests/test_cart.py::TestCart::test_total[1]"], [])
        {
            Output = new Dictionary<string, string> { ["Shop.CartTests.Total(n: 1)"] = "wrote", ["tests/test_cart.py::TestCart::test_total[1]"] = "wrote" },
        };

        Assert.StartsWith("[the passing tests", TestRunText.Written(new TestRun(TestRunState.Passed, outcomes, null, "passed"), [name], 80));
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

    [Fact]
    public async Task Run_tests_refuses_before_building_when_rebase_onto_workspace_conflicts_and_notes_clean_rebase()
    {
        var environment = new RecordingEnvironment(temp);
        var runner = Runner(environment, []);
        var work = new FakeWorkChanges();
        work.Conflicts.Add("src/a.cs");
        work.Rebased.Add("src/b.cs");
        var tool = new RunTestsTool(runner, work);

        var conflict = await tool.InvokeAsync([], Token);
        Assert.True(conflict.IsError);
        Assert.Contains("src/a.cs", conflict.Content);
        Assert.Contains("src/b.cs", conflict.Content);
        Assert.Empty(environment.Commands);

        work.Conflicts.Clear();
        var clean = await tool.InvokeAsync([], Token);
        Assert.False(clean.IsError);
        Assert.Contains("[rebased onto updated workspace: src/b.cs", clean.Content);
        Assert.Single(environment.Commands);
    }
}
