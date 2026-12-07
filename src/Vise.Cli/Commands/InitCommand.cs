using System.CommandLine;
using System.Text.Json.Nodes;
using Vise.Cli.Init;
using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Init;
using Vise.Config.Paths;
using Vise.Config.Project;

namespace Vise.Cli.Commands;

/// <summary><c>vise init</c>: prepare <c>.vise</c>, inspect readiness, print schemas, apply config, or manage providers.</summary>
internal static class InitCommand
{
    public static Command Create()
    {
        var workspace = CommonOptions.Workspace();
        var json = new Option<bool>("--json") { Description = "Print machine-readable JSON." };
        var schema = new Option<string?>("--schema") { Description = "Print built-in JSON Schema (project, providers, all) and exit." };
        var preset = new Option<string?>("--preset") { Description = "Apply a starter preset (dotnet, node, python, rust, go) to .vise/vise.json." };
        var apply = new Option<string?>("--apply") { Description = "Merge a validated JSON config patch from a file path or '-' for stdin." };
        var local = new Option<bool>("--local") { Description = "Write --apply or config flags to .vise/local.json instead of .vise/vise.json." };
        var replace = new Option<bool>("--replace") { Description = "Replace the target config file instead of merging." };
        var buildCmd = new Option<string?>("--build-cmd") { Description = "Set build.command." };
        var testCmd = new Option<string?>("--test-cmd") { Description = "Set tests.command." };
        var testFormat = new Option<string?>("--test-format") { Description = "Set tests.results.format (trx, junit, xunit, lines, exit-code)." };
        var testResults = new Option<string?>("--test-results") { Description = "Set tests.results.files glob." };
        var testFiles = new Option<string[]>("--test-files") { Description = "Set tests.files globs (repeatable).", AllowMultipleArgumentsPerToken = true };
        var reviewProvider = new Option<string?>("--review-provider") { Description = "Set review.provider." };
        var windowTokens = new Option<long?>("--window-tokens") { Description = "Set history.windowTokens." };
        var check = new Option<bool>("--check") { Description = "Validate project and provider readiness; exit 1 when errors remain." };
        var checkTests = new Option<bool>("--check-tests") { Description = "Implies --check; also run build and tests with an empty overlay." };
        var checkTestFilter = new Option<string[]>("--check-test-filter") { Description = "Optional test selection names for --check-tests.", AllowMultipleArgumentsPerToken = true };

        var command = new Command("init", "Prepare .vise, inspect readiness, print schemas, and configure the project.")
        {
            workspace, json, schema, preset, apply, local, replace,
            buildCmd, testCmd, testFormat, testResults, testFiles, reviewProvider, windowTokens,
            check, checkTests, checkTestFilter,
        };
        command.Subcommands.Add(InitProviderCommand.Create());

        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(async () =>
        {
            if (result.GetValue(schema) is { Length: > 0 } schemaTarget)
            {
                Console.Write(InitSchemas.Format(schemaTarget));
                return 0;
            }

            var project = new ProjectPaths(result.WorkspaceOrCurrent(workspace).FullName);
            var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
            var targetLocal = result.GetValue(local);
            var replaceTarget = result.GetValue(replace);

            if (result.GetValue(preset) is { Length: > 0 } presetName)
            {
                ProjectConfigWriter.Apply(project.ViseDir, ProjectPresets.Get(presetName), targetLocal, replaceTarget);
                replaceTarget = false;
            }

            if (result.GetValue(apply) is { Length: > 0 } applySource)
            {
                var (raw, label) = ReadPatch(applySource);
                ProjectConfigWriter.ApplyJson(project.ViseDir, raw, label, targetLocal, replaceTarget);
                replaceTarget = false;
            }

            var flagPatch = BuildFlagPatch(
                result.GetValue(buildCmd),
                result.GetValue(testCmd),
                result.GetValue(testFormat),
                result.GetValue(testResults),
                result.GetValue(testFiles),
                result.GetValue(reviewProvider),
                result.GetValue(windowTokens));
            if (flagPatch.Count > 0)
            {
                ProjectConfigWriter.Apply(project.ViseDir, flagPatch, targetLocal, replaceTarget);
            }

            var user = UserPaths.FromEnvironment();
            var (report, config) = InitInspector.Inspect(project, vcs, user, Environment.GetEnvironmentVariable);
            var runTests = result.GetValue(checkTests);
            if (runTests)
            {
                var filter = result.GetValue(checkTestFilter) ?? [];
                report = await InitChecker.RunTestsAsync(report, project, config, vcs, filter, cancellationToken);
            }

            Console.WriteLine(result.GetValue(json) ? InitInspector.FormatJson(report) : InitInspector.FormatText(report));
            return (result.GetValue(check) || runTests) && !report.Ready ? 1 : 0;
        }));

        return command;
    }

    private static (string Content, string Label) ReadPatch(string source)
    {
        if (source == "-")
        {
            return (Console.In.ReadToEnd(), "stdin");
        }

        if (!File.Exists(source))
        {
            throw new ConfigException($"patch file not found: {source}");
        }

        return (File.ReadAllText(source), source);
    }

    private static JsonObject BuildFlagPatch(
        string? buildCmd,
        string? testCmd,
        string? testFormat,
        string? testResults,
        string[]? testFiles,
        string? reviewProvider,
        long? windowTokens)
    {
        var patch = new JsonObject();
        if (buildCmd is { Length: > 0 })
        {
            patch["build"] = new JsonObject { ["command"] = buildCmd };
        }

        var tests = new JsonObject();
        if (testCmd is { Length: > 0 })
        {
            tests["command"] = testCmd;
        }

        var results = new JsonObject();
        if (testFormat is { Length: > 0 })
        {
            results["format"] = testFormat;
        }

        if (testResults is { Length: > 0 })
        {
            results["files"] = testResults;
        }

        if (results.Count > 0)
        {
            tests["results"] = results;
        }

        if (testFiles is { Length: > 0 })
        {
            tests["files"] = new JsonArray([.. testFiles.Select(f => (JsonNode?)JsonValue.Create(f))]);
        }

        if (tests.Count > 0)
        {
            patch["tests"] = tests;
        }

        if (reviewProvider is { Length: > 0 })
        {
            patch["review"] = new JsonObject { ["provider"] = reviewProvider };
        }

        if (windowTokens is { } wt)
        {
            patch["history"] = new JsonObject { ["windowTokens"] = wt };
        }

        return patch;
    }
}
