using Vise.TestSupport;
using Vise.Testing.Parsers;

namespace Vise.Testing.Tests;

public class ParserTests
{
    [Fact]
    public void Trx_lists_passed_and_failed_tests_with_their_messages()
    {
        using var results = new TempWorkspace().With("run/a.trx", """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="Calc.Adds" outcome="Passed" />
                <UnitTestResult testName="Calc.Divides" outcome="Failed">
                  <Output><ErrorInfo><Message>Expected 2 but was 3</Message></ErrorInfo></Output>
                </UnitTestResult>
                <UnitTestResult testName="Calc.Skipped" outcome="NotExecuted" />
              </Results>
            </TestRun>
            """);

        var outcomes = new TrxParser("**/*.trx").Parse(results.Root, "");

        Assert.Equal(["Calc.Adds"], outcomes.Passed);
        var failure = Assert.Single(outcomes.Failed);
        Assert.Equal(("Calc.Divides", "Expected 2 but was 3"), (failure.Name, failure.Message));
    }

    [Fact]
    public void JUnit_names_tests_by_class_and_skips_skipped_ones()
    {
        using var results = new TempWorkspace().With("report.xml", """
            <testsuites><testsuite name="s">
              <testcase classname="test_calc" name="test_add" />
              <testcase classname="test_calc" name="test_avg"><failure message="ZeroDivisionError">trace</failure></testcase>
              <testcase classname="test_calc" name="test_err"><error>boom</error></testcase>
              <testcase classname="test_calc" name="test_skip"><skipped /></testcase>
            </testsuite></testsuites>
            """);

        var outcomes = new JUnitParser("*.xml").Parse(results.Root, "");

        Assert.Equal(["test_calc.test_add"], outcomes.Passed);
        Assert.Equal([("test_calc.test_avg", "ZeroDivisionError"), ("test_calc.test_err", "boom")], outcomes.Failed.Select(f => (f.Name, f.Message)));
    }

    [Fact]
    public void Lines_reads_go_test_verbose_output_with_project_patterns()
    {
        const string output = "=== RUN   TestAdd\n--- PASS: TestAdd (0.00s)\n=== RUN   TestAvg\n--- FAIL: TestAvg (0.00s)\nFAIL\n";

        var outcomes = new LinesParser(@"^--- PASS: (?<name>\S+)", @"^--- FAIL: (?<name>\S+)").Parse("", output);

        Assert.Equal(["TestAdd"], outcomes.Passed);
        Assert.Equal("TestAvg", Assert.Single(outcomes.Failed).Name);
    }

    [Fact]
    public void Lines_default_protocol_carries_the_failure_message()
    {
        var outcomes = new LinesParser("^PASS (?<name>.+)$", "^FAIL (?<name>[^:]+)(?:: (?<message>.*))?$").Parse("", "PASS a\r\nFAIL b: wrong total\r\n");

        Assert.Equal(["a"], outcomes.Passed);
        Assert.Equal(("b", "wrong total"), (outcomes.Failed[0].Name, outcomes.Failed[0].Message));
    }
}
