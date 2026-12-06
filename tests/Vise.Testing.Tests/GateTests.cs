using Vise.Abstractions.Env;
using Vise.Config.Project;
using Vise.TestSupport;
using Vise.Testing.Gates;

namespace Vise.Testing.Tests;

public sealed class GateTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly ProjectConfig Config = new()
    {
        Tests = new TestConfig { Command = "test", Results = new ResultsConfig { Format = "lines" } },
    };

    /// <summary>Answers the test command with the next scripted output; the first answer is for the work, the second for the base.</summary>
    private sealed class ScriptedTests(TempWorkspace temp, params string[] outputs) : IEnvironment
    {
        public int Runs { get; private set; }

        public string Name => "scripted";

        public Task<EnvironmentRun> RunAsync(IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
        {
            var output = outputs[Runs++];
            var log = Path.Combine(temp.Root, $"{Runs}.log");
            File.WriteAllText(log, output);
            var exit = output.Contains("FAIL", StringComparison.Ordinal) ? 1 : 0;
            return Task.FromResult(EnvironmentRun.Of([new CommandResult(commands[^1].Command, exit, CommandEnd.Exited, output, log, TimeSpan.Zero)]));
        }
    }

    private FullRunGate FullRun(ScriptedTests environment, FakeWorkChanges work)
    {
        var runner = new TestRunner(Config, environment, Path.Combine(temp.Root, "results"));
        var baseFailures = new BaseFailures(Path.Combine(temp.Root, "base"), "base-1", ct => runner.RunAsync(new Dictionary<string, byte[]?>(), [], true, ct));
        return new FullRunGate(runner, work, baseFailures);
    }

    [Fact]
    public async Task A_run_whose_results_name_no_test_is_no_pass()
    {
        var verdict = await FullRun(new ScriptedTests(temp, "built, nothing ran\n"), new FakeWorkChanges()).CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.Contains("name no test that ran", verdict.Feedback);
    }

    [Fact]
    public async Task Results_that_cannot_be_read_are_an_error_not_a_crash()
    {
        var config = new ProjectConfig { Tests = new TestConfig { Command = "test", Results = new ResultsConfig { Format = "junit", Files = "*.xml" } } };
        var environment = new ScriptedTests(temp, "done\n");
        var results = Path.Combine(temp.Root, "results");
        var runner = new TestRunner(config, new BrokenResults(environment), results);

        var run = await runner.RunAsync(new Dictionary<string, byte[]?>(), [], build: false, Token);

        Assert.Equal(TestRunState.Error, run.State);
        Assert.Contains("could not be read", run.Reason);
    }

    // Writes a results file that is not XML into the run's results folder.
    private sealed class BrokenResults(IEnvironment inner) : IEnvironment
    {
        public string Name => inner.Name;

        public Task<EnvironmentRun> RunAsync(IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
        {
            File.WriteAllText(Path.Combine(resultsDirectory, "report.xml"), "<testsuite><testcase");
            return inner.RunAsync(changes, commands, resultsDirectory, cancellationToken);
        }
    }

    [Fact]
    public async Task A_green_full_run_passes()
    {
        var verdict = await FullRun(new ScriptedTests(temp, "PASS A\n"), new FakeWorkChanges()).CheckAsync("STATUS: done", Token);

        Assert.True(verdict.Passed);
    }

    [Fact]
    public async Task A_new_failure_is_refused_and_an_old_one_is_not_the_agents()
    {
        var environment = new ScriptedTests(temp, "FAIL Old: broken on base\nFAIL New: mine\n", "FAIL Old: broken on base\nPASS New\n");

        var verdict = await FullRun(environment, new FakeWorkChanges()).CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.Contains("[FAIL] New: mine", verdict.Feedback);
        Assert.DoesNotContain("[FAIL] Old", verdict.Feedback);
    }

    [Fact]
    public async Task Only_failures_the_base_has_too_pass_and_the_base_is_measured_once()
    {
        var environment = new ScriptedTests(temp, "FAIL Old: x\n", "FAIL Old: x\n", "FAIL Old: x\n");
        var gate = FullRun(environment, new FakeWorkChanges());

        Assert.True((await gate.CheckAsync("STATUS: done", Token)).Passed);
        Assert.True((await gate.CheckAsync("STATUS: done", Token)).Passed);
        Assert.Equal(3, environment.Runs);
    }

    [Fact]
    public async Task A_conflict_with_the_moved_workspace_is_refused_before_any_run()
    {
        var work = new FakeWorkChanges();
        work.Conflicts.Add("src/a.cs");
        var environment = new ScriptedTests(temp);

        var verdict = await FullRun(environment, work).CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.Contains("src/a.cs", verdict.Feedback);
        Assert.Equal(0, environment.Runs);
    }

    [Fact]
    public async Task Done_on_the_work_of_a_red_test_run_is_sent_back_once_and_a_changed_work_is_not()
    {
        var work = new FakeWorkChanges().Change("src/Calc.cs", "a\n", "b\n");
        var memory = new TestRunMemory();
        var tool = new RunTestsTool(new TestRunner(Config, new ScriptedTests(temp, "FAIL CalcTests.Avg: off by one", "FAIL CalcTests.Avg: off by one"), Path.Combine(temp.Root, "r")), work, memory);
        var gate = new RedTestsGate(work, memory);

        await tool.InvokeAsync([], Token);
        var first = await gate.CheckAsync("STATUS: done", Token);
        var again = await gate.CheckAsync("STATUS: done", Token);
        await tool.InvokeAsync([], Token);
        work.Change("src/Calc.cs", "a\n", "c\n");
        var changed = await new RedTestsGate(work, memory).CheckAsync("STATUS: done", Token);

        Assert.False(first.Passed);
        Assert.Contains("CalcTests.Avg", first.Feedback);
        Assert.True(again.Passed);
        Assert.True(changed.Passed);
    }

    [Fact]
    public async Task A_green_full_run_on_the_same_work_clears_an_earlier_red_run()
    {
        var work = new FakeWorkChanges().Change("src/Calc.cs", "a\n", "b\n");
        var memory = new TestRunMemory();
        var environment = new ScriptedTests(temp, "FAIL CalcTests.Avg: off by one", "PASS CalcTests.Avg\n");
        var runner = new TestRunner(Config, environment, Path.Combine(temp.Root, "r"));
        var fullRun = new FullRunGate(runner, work, new BaseFailures(Path.Combine(temp.Root, "base"), "b", _ => throw new InvalidOperationException()), memory);

        await new RunTestsTool(runner, work, memory).InvokeAsync([], Token);
        var full = await fullRun.CheckAsync("STATUS: done", Token);
        var red = await new RedTestsGate(work, memory).CheckAsync("STATUS: done", Token);

        Assert.True(full.Passed);
        Assert.True(red.Passed);
    }

    [Fact]
    public async Task A_run_refused_before_it_started_is_no_red_run()
    {
        var work = new FakeWorkChanges().Change("src/Calc.cs", "a\n", "b\n");
        var memory = new TestRunMemory();
        var tool = new RunTestsTool(new TestRunner(Config, new ScriptedTests(temp), Path.Combine(temp.Root, "r")), work, memory);

        await tool.InvokeAsync(new System.Text.Json.Nodes.JsonObject { ["tests"] = new System.Text.Json.Nodes.JsonArray("A; rm x") }, Token);

        Assert.True((await new RedTestsGate(work, memory).CheckAsync("STATUS: done", Token)).Passed);
        Assert.Equal(0, memory.Runs);
    }

    [Fact]
    public async Task A_crashed_test_host_is_an_error_even_with_failures_listed()
    {
        var config = new ProjectConfig { Tests = new TestConfig { Command = "test", Results = new ResultsConfig { Format = "junit", Files = "*.xml" } } };
        var results = Path.Combine(temp.Root, "results");
        var runner = new TestRunner(config, new WritesResults(new ScriptedTests(temp, "done\n"),
            "<testsuite name=\"s\"><error message=\"the test host crashed\"/><testcase classname=\"c\" name=\"known\"><failure message=\"x\"/></testcase></testsuite>"), results);

        var run = await runner.RunAsync(new Dictionary<string, byte[]?>(), [], build: false, Token);

        Assert.Equal(TestRunState.Error, run.State);
        Assert.Contains("the test host crashed", run.Reason);
    }

    private sealed class WritesResults(IEnvironment inner, string xml) : IEnvironment
    {
        public string Name => inner.Name;

        public Task<EnvironmentRun> RunAsync(IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
        {
            File.WriteAllText(Path.Combine(resultsDirectory, "report.xml"), xml);
            return inner.RunAsync(changes, commands, resultsDirectory, cancellationToken);
        }
    }

    private static TestChangesGate TestChanges(FakeWorkChanges work, string glob = "tests/**") => new(work, new TestConfig { Command = "x", Files = [glob] });

    [Fact]
    public async Task Only_the_tests_changed_section_and_the_exact_path_explain_a_change()
    {
        var work = new FakeWorkChanges().Change("tests/CalcTests.cs", "Assert.Equal(2, Calc.Avg());\n", "Assert.Equal(0, Calc.Avg());\n");

        var inNotes = await TestChanges(work).CheckAsync("STATUS: done\nTESTS CHANGED: none\nNOTES: tests/CalcTests.cs was hard to read", Token);
        var otherFile = await TestChanges(work).CheckAsync("STATUS: done\nTESTS CHANGED: tests/CalcTests.cs.orig - 2 -> 0, see the brief", Token);

        Assert.False(inNotes.Passed);
        Assert.False(otherFile.Passed);
    }

    [Fact]
    public async Task A_removed_copy_of_a_repeated_assertion_and_a_test_turned_off_need_an_explanation()
    {
        var work = new FakeWorkChanges()
            .Change("tests/a/CalcTests.cs", "Assert.True(ok);\nAssert.True(ok);\n", "Assert.True(ok);\n")
            .Change("tests/a/MoreTests.cs", "[Fact]\npublic void Sums() {}\n", "[Fact(Skip = \"later\")]\npublic void Sums() {}\n");

        var verdict = await TestChanges(work, "*Tests.cs").CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.Contains("tests/a/CalcTests.cs: Assert.True(ok);", verdict.Feedback);
        Assert.Contains("tests/a/MoreTests.cs: turns a test off: [Fact(Skip = \"later\")]", verdict.Feedback);
    }

    [Theory]
    [InlineData("Assert.True(cart.HasBulkRate);", "Assert.False(cart.HasBulkRate);", "True -> False")]
    [InlineData("Assert.True(hungryShare > 0.5);", "Assert.True(fedShare < 0.5);", "bound 0.5: above -> below")]
    [InlineData("assert total == 10", "assert total != 10", "== -> !=")]
    [InlineData("Assert.Null(order);", "Assert.NotNull(order);", "Null -> NotNull")]
    [InlineData("expect(total).toBe(10);", "expect(total).not.toBe(10);", ".toBe( -> .not.toBe(")]
    public async Task An_inverted_assertion_is_sent_back_once_even_when_explained(string before, string after, string how)
    {
        var work = new FakeWorkChanges().Change("tests/CalcTests.cs", before + "\n", after + "\n");
        var gate = TestChanges(work);
        const string Report = "STATUS: done\nTESTS CHANGED: tests/CalcTests.cs - the brief says so";

        var first = await gate.CheckAsync(Report, Token);
        var second = await gate.CheckAsync(Report, Token);

        Assert.False(first.Passed);
        Assert.Contains($"FLIPPED ({how})", first.Feedback);
        Assert.True(second.Passed);
    }

    [Fact]
    public async Task An_inversion_the_work_adds_after_one_was_sent_back_is_sent_back_too()
    {
        var work = new FakeWorkChanges().Change("tests/CalcTests.cs", "Assert.True(a);\nAssert.True(b);\n", "Assert.False(a);\nAssert.True(b);\n");
        var gate = TestChanges(work);
        const string Report = "STATUS: done\nTESTS CHANGED: tests/CalcTests.cs - the brief says so";

        var first = await gate.CheckAsync(Report, Token);
        work.Change("tests/CalcTests.cs", "Assert.True(a);\nAssert.True(b);\n", "Assert.False(a);\nAssert.False(b);\n");
        var second = await gate.CheckAsync(Report, Token);
        var third = await gate.CheckAsync(Report, Token);

        Assert.False(first.Passed);
        Assert.False(second.Passed);
        Assert.Contains("Assert.False(b);", second.Feedback);
        Assert.True(third.Passed);
    }

    [Fact]
    public async Task A_bound_turned_around_is_paired_with_the_line_about_the_same_value()
    {
        var work = new FakeWorkChanges().Change("tests/ShareTests.cs",
            "Assert.True(poorShare < 0.5);\nAssert.True(hungryPetShare < 0.5);\n",
            "Assert.True(fullArrowShare > 0.5);\nAssert.True(hungryShare > 0.5);\n");

        var verdict = await TestChanges(work).CheckAsync("STATUS: done\nTESTS CHANGED: tests/ShareTests.cs - the brief says so", Token);

        Assert.Contains("`Assert.True(hungryPetShare < 0.5);` -> `Assert.True(hungryShare > 0.5);`", verdict.Feedback);
    }

    [Fact]
    public async Task A_changed_value_is_not_an_inversion()
    {
        var work = new FakeWorkChanges().Change("tests/CalcTests.cs", "Assert.Equal(2, Calc.Avg());\n", "Assert.Equal(3, Calc.Avg());\n");

        var verdict = await TestChanges(work).CheckAsync("STATUS: done\nTESTS CHANGED: tests/CalcTests.cs - 2 -> 3, the brief's new rate", Token);

        Assert.True(verdict.Passed);
    }

    [Fact]
    public async Task A_removed_assertion_needs_an_explanation()
    {
        var work = new FakeWorkChanges().Change("tests/CalcTests.cs", "Assert.Equal(2, Calc.Avg());\nvar x = 1;\n", "var x = 1;\n");

        var verdict = await TestChanges(work).CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.Contains("tests/CalcTests.cs: Assert.Equal(2, Calc.Avg());", verdict.Feedback);
    }

    [Fact]
    public async Task An_assertion_change_explained_under_tests_changed_passes()
    {
        var work = new FakeWorkChanges().Change("tests/CalcTests.cs", "Assert.Equal(2, Calc.Avg());\n", "Assert.Equal(0, Calc.Avg());\n");

        var verdict = await TestChanges(work).CheckAsync("STATUS: done\nTESTS CHANGED: tests/CalcTests.cs - 2 -> 0, the old value assumed a non-empty list", Token);

        Assert.True(verdict.Passed);
    }

    [Fact]
    public async Task Added_assertions_and_non_test_files_need_nothing()
    {
        var work = new FakeWorkChanges()
            .Change("tests/CalcTests.cs", "Assert.True(a);\n", "Assert.True(a);\nAssert.True(b);\n")
            .Change("src/Calc.cs", "Assert.Fail();\n", "");

        Assert.True((await TestChanges(work).CheckAsync("STATUS: done", Token)).Passed);
    }
}
