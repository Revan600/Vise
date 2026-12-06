using Vise.TestSupport;
using Vise.Testing.Parsers;

namespace Vise.Testing.Tests;

public class ParserTests
{
    [Fact]
    public void Trx_counts_the_cases_of_a_data_driven_test_once_and_reports_a_crashed_host()
    {
        using var results = new TempWorkspace().With("run/a.trx", """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="Calc.Rows" outcome="Passed">
                  <InnerResults>
                    <UnitTestResult testName="Calc.Rows(1)" outcome="Passed"><Output><StdOut>rate 0.1</StdOut></Output></UnitTestResult>
                    <UnitTestResult testName="Calc.Rows(2)" outcome="Passed" />
                  </InnerResults>
                </UnitTestResult>
              </Results>
              <ResultSummary outcome="Failed">
                <RunInfos><RunInfo outcome="Error"><Text>The active test run was aborted: the test host crashed.</Text></RunInfo></RunInfos>
              </ResultSummary>
            </TestRun>
            """);

        var outcomes = new TrxParser("**/*.trx").Parse(results.Root, "");

        Assert.Equal(["Calc.Rows(1)", "Calc.Rows(2)"], outcomes.Passed);
        Assert.Equal(["The active test run was aborted: the test host crashed."], outcomes.Problems);
        Assert.Equal("rate 0.1", outcomes.Output["Calc.Rows(1)"]);
    }

    [Fact]
    public void Trx_takes_a_parent_without_cases_for_a_test_and_a_failed_summary_without_failures_for_a_problem()
    {
        using var results = new TempWorkspace().With("run/a.trx", """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="Calc.Rows" outcome="Passed"><InnerResults /></UnitTestResult>
              </Results>
              <ResultSummary outcome="Failed" />
            </TestRun>
            """);

        var outcomes = new TrxParser("**/*.trx").Parse(results.Root, "");

        Assert.Equal(["Calc.Rows"], outcomes.Passed);
        Assert.Equal(["the run's outcome is Failed"], outcomes.Problems);
    }

    [Fact]
    public void JUnit_reads_the_errors_of_a_suite_of_suites()
    {
        using var results = new TempWorkspace().With("report.xml", """
            <testsuites><testsuite name="all">
              <error message="conftest.py would not import" />
              <testsuite name="s" tests="1"><testcase classname="calc" name="add" /></testsuite>
            </testsuite></testsuites>
            """);

        var outcomes = new JUnitParser("**/*.xml").Parse(results.Root, "");

        Assert.Equal(["calc.add"], outcomes.Passed);
        Assert.Equal(["suite all: conftest.py would not import"], outcomes.Problems);
    }

    [Fact]
    public void Xunit_reports_failures_outside_any_test()
    {
        using var results = new TempWorkspace().With("r.xml", """
            <assemblies><assembly>
              <collection><test name="Calc.Adds" result="Pass"><output>sum 3</output></test></collection>
              <errors><error type="class-cleanup" name="Calc"><failure><message>fixture threw</message></failure></error></errors>
            </assembly></assemblies>
            """);

        var outcomes = new XunitParser("**/*.xml").Parse(results.Root, "");

        Assert.Equal(["Calc.Adds"], outcomes.Passed);
        Assert.Equal(["class-cleanup Calc: fixture threw"], outcomes.Problems);
        Assert.Equal("sum 3", outcomes.Output["Calc.Adds"]);
    }

    [Fact]
    public void JUnit_reads_a_namespace_suite_errors_and_disabled_tests()
    {
        using var results = new TempWorkspace().With("report.xml", """
            <testsuites xmlns="urn:junit"><testsuite name="s" tests="4" disabled="1" failures="0" errors="0">
              <error message="setUpClass failed" />
              <testcase classname="calc" name="add"><system-out>3</system-out></testcase>
              <testcase classname="calc" name="avg" />
            </testsuite></testsuites>
            """);

        var outcomes = new JUnitParser("**/*.xml").Parse(results.Root, "");

        Assert.Equal(["calc.add", "calc.avg"], outcomes.Passed);
        Assert.Equal(1, outcomes.UnnamedPassed);
        Assert.Equal(["suite s: setUpClass failed"], outcomes.Problems);
        Assert.Equal("3", outcomes.Output["calc.add"]);
    }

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
        Assert.Equal(1, outcomes.PassedCount);
    }

    [Fact]
    public void A_suite_that_lists_only_its_failures_counts_the_rest_of_its_total_as_passed()
    {
        using var results = new TempWorkspace().With("server.xml", """
            <testsuites>
              <testsuite name="Shop.Tests" tests="386" failures="1" errors="0" skipped="2">
                <testcase name="Shop.Tests.PriceTests.Bulk"><failure message="expected 0.1">trace</failure></testcase>
              </testsuite>
              <testsuite name="Other.Tests" tests="4" failures="0"></testsuite>
              <testsuite name="Listed" tests="1"><testcase name="Listed.One" /></testsuite>
            </testsuites>
            """);

        var outcomes = new JUnitParser("*.xml").Parse(results.Root, "");

        Assert.Equal(383 + 4 + 1, outcomes.PassedCount);
        Assert.Equal(["Listed.One"], outcomes.Passed);
        Assert.Single(outcomes.Failed);
    }

    [Fact]
    public void Xunit_xml_reads_passes_and_failures_with_their_messages()
    {
        using var results = new TempWorkspace().With("results.xml", """
            <assemblies><assembly name="Shop.Tests.dll"><collection name="c">
              <test name="Shop.Tests.PriceTests.Adds" type="Shop.Tests.PriceTests" method="Adds" result="Pass" time="0.01" />
              <test name="Shop.Tests.PriceTests.Bulk(quantity: 10)" type="Shop.Tests.PriceTests" method="Bulk" result="Fail" time="0.02">
                <failure exception-type="Xunit.Sdk.EqualException"><message><![CDATA[Assert.Equal() Failure
            Expected: 0.1
            Actual:   0]]></message><stack-trace>at ...</stack-trace></failure>
              </test>
              <test name="Shop.Tests.PriceTests.Later" type="Shop.Tests.PriceTests" method="Later" result="Skip"><reason>later</reason></test>
            </collection></assembly></assemblies>
            """);

        var outcomes = new XunitParser("*.xml").Parse(results.Root, "");

        Assert.Equal(["Shop.Tests.PriceTests.Adds"], outcomes.Passed);
        var failure = Assert.Single(outcomes.Failed);
        Assert.Equal("Shop.Tests.PriceTests.Bulk(quantity: 10)", failure.Name);
        Assert.StartsWith("Assert.Equal() Failure", failure.Message);
        Assert.Contains("Actual:   0", failure.Message);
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
