using System.Text.Json.Nodes;
using Vise.Cli;
using Vise.Integration.Tests.TestTask;
using Vise.TestSupport;

namespace Vise.Integration.Tests;

[Collection(ViseHome.Collection)]
public sealed class InitCommandTests : IDisposable
{
    private readonly GitRepo repo = new();
    private readonly TempWorkspace home = new();
    private readonly string? previousHome = Environment.GetEnvironmentVariable("VISE_HOME");

    public InitCommandTests() => Environment.SetEnvironmentVariable("VISE_HOME", home.Root);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("VISE_HOME", previousHome);
        repo.Dispose();
        home.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Init_schema_prints_valid_json_without_needing_a_repository()
    {
        foreach (var target in new[] { "project", "providers", "all" })
        {
            var (exit, stdout, stderr) = await RunCliAsync(["init", "--schema", target]);
            Assert.Equal(0, exit);
            Assert.Equal("", stderr);
            Assert.IsType<JsonObject>(JsonNode.Parse(stdout));
        }
    }

    [Fact]
    public async Task Agent_can_inspect_configure_and_verify_a_project_end_to_end()
    {
        repo.Write("package.json", "{}\n");
        repo.Commit();

        var (initExit, initOut, _) = await RunCliAsync(["init", "--workspace", repo.Root, "--json"]);
        Assert.Equal(0, initExit);
        var initial = Assert.IsType<JsonObject>(JsonNode.Parse(initOut));
        Assert.False(initial["ready"]!.GetValue<bool>());
        Assert.Contains("node", initial["detectedPresets"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.NotEmpty(initial["languages"]!.AsArray());

        var (failCheckExit, _, _) = await RunCliAsync(["init", "--workspace", repo.Root, "--check", "--json"]);
        Assert.Equal(1, failCheckExit);

        const string secret = "sk-never-leak-this-key";
        var (provExit, provOut, _) = await RunCliAsync(
            [
                "init", "provider",
                "--name", "ds",
                "--api", "openAi",
                "--url", "https://openrouter.ai/api/v1/chat/completions",
                "--model", "deepseek/deepseek-chat",
                "--thinking", "openRouter",
                "--key-stdin",
                "--json",
            ],
            stdin: secret + "\n");
        Assert.Equal(0, provExit);
        Assert.DoesNotContain(secret, provOut, StringComparison.Ordinal);
        var provJson = Assert.IsType<JsonObject>(JsonNode.Parse(provOut));
        Assert.Equal("added", provJson["action"]!.GetValue<string>());
        Assert.True(provJson["provider"]!["hasKey"]!.GetValue<bool>());

        var (applyExit, applyOut, _) = await RunCliAsync(
            ["init", "--workspace", repo.Root, "--preset", "node", "--apply", "-", "--json"],
            stdin: """{ "review": { "provider": "ds" } }""");
        Assert.Equal(0, applyExit);
        var readyReport = Assert.IsType<JsonObject>(JsonNode.Parse(applyOut));
        Assert.True(readyReport["ready"]!.GetValue<bool>());
        Assert.DoesNotContain(secret, applyOut, StringComparison.Ordinal);

        var (checkExit, _, _) = await RunCliAsync(["init", "--workspace", repo.Root, "--check", "--json"]);
        Assert.Equal(0, checkExit);

        var (badExit, _, badErr) = await RunCliAsync(
            ["init", "--workspace", repo.Root, "--apply", "-"],
            stdin: """{ "unknownSetting": true }""");
        Assert.Equal(2, badExit);
        Assert.Contains("unknownSetting", badErr, StringComparison.Ordinal);

        var (removeExit, removeOut, _) = await RunCliAsync(["init", "provider", "--name", "ds", "--remove", "--json"]);
        Assert.Equal(0, removeExit);
        Assert.True(Assert.IsType<JsonObject>(JsonNode.Parse(removeOut))["removed"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Init_check_tests_runs_real_tests_and_flags_zero_parsed_results()
    {
        var python = LocalPython.Require(Assert.Skip);
        repo.Write("README.md", "ok\n");
        repo.Commit();

        var (provExit, _, _) = await RunCliAsync(
            ["init", "provider", "--name", "ds", "--api", "openAi", "--url", "https://example.com/v1", "--model", "m", "--key-stdin"],
            stdin: "sk-test\n");
        Assert.Equal(0, provExit);

        var passCmd = $"{python} -c \"print('PASS smoke_one')\"";
        var (okExit, okOut, _) = await RunCliAsync([
            "init", "--workspace", repo.Root,
            "--test-cmd", passCmd,
            "--test-format", "lines",
            "--test-files", "tests/**",
            "--check-tests", "--json",
        ]);
        Assert.Equal(0, okExit);
        var okJson = Assert.IsType<JsonObject>(JsonNode.Parse(okOut));
        Assert.True(okJson["ready"]!.GetValue<bool>());
        Assert.True(okJson["testCheck"]!["ok"]!.GetValue<bool>());
        Assert.Equal(1, okJson["testCheck"]!["passed"]!.GetValue<int>());
        Assert.Equal(0, okJson["testCheck"]!["failed"]!.GetValue<int>());
        Assert.Equal("?? .vise/", repo.Git("status", "--porcelain").Trim());

        var zeroCmd = $"{python} -c \"print('nothing matched')\"";
        var (zeroExit, zeroOut, _) = await RunCliAsync([
            "init", "--workspace", repo.Root,
            "--test-cmd", zeroCmd,
            "--check-tests", "--json",
        ]);
        Assert.Equal(1, zeroExit);
        var zeroJson = Assert.IsType<JsonObject>(JsonNode.Parse(zeroOut));
        Assert.False(zeroJson["ready"]!.GetValue<bool>());
        Assert.False(zeroJson["testCheck"]!["ok"]!.GetValue<bool>());
        Assert.Contains("name no test that ran", zeroJson["testCheck"]!["reason"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliAsync(string[] args, string? stdin = null)
    {
        var prevOut = Console.Out;
        var prevErr = Console.Error;
        var prevIn = Console.In;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        using var inReader = stdin is null ? null : new StringReader(stdin);
        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        if (inReader is not null)
        {
            Console.SetIn(inReader);
        }

        try
        {
            var exit = await CliApplication.Create().Parse(args).InvokeAsync(cancellationToken: Token);
            return (exit, outWriter.ToString(), errWriter.ToString());
        }
        finally
        {
            Console.SetOut(prevOut);
            Console.SetError(prevErr);
            Console.SetIn(prevIn);
        }
    }
}
