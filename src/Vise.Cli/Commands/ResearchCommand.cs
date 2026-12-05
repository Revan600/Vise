using System.CommandLine;
using Vise.Abstractions.Tools;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Providers;
using Vise.Contracts.Events;
using Vise.Core.Agent;
using Vise.Events;
using Vise.Prompts;
using Vise.Providers;
using Vise.Providers.Http;
using Vise.Tools.Files;
using Vise.Tools.Registry;
using Vise.Tools.Sandbox;

namespace Vise.Cli.Commands;

/// <summary><c>vise research</c>: answers a question by reading the workspace; changes nothing.</summary>
public static class ResearchCommand
{
    private static readonly TimeSpan ModelTimeout = TimeSpan.FromMinutes(15);

    public static Command Create()
    {
        var zone = new Option<string>("--zone") { Description = "Name of this run's session.", Required = true };
        var brief = new Option<FileInfo>("--brief") { Description = "Markdown file with the question.", Required = true };
        var provider = new Option<string>("--provider") { Description = "Provider name from providers.json.", Required = true };
        var workspace = new Option<DirectoryInfo>("--workspace") { Description = "Project root; default the current folder." };
        var command = new Command("research", "Answer a question about the workspace by reading it.") { zone, brief, provider, workspace };
        command.SetAction((result, cancellationToken) => RunAsync(
            result.GetValue(zone)!,
            result.GetValue(brief)!,
            result.GetValue(provider)!,
            result.GetValue(workspace) ?? new DirectoryInfo(Environment.CurrentDirectory),
            cancellationToken));
        return command;
    }

    private static async Task<int> RunAsync(string zone, FileInfo brief, string providerName, DirectoryInfo workspace, CancellationToken cancellationToken)
    {
        try
        {
            return await RunCheckedAsync(zone, brief, providerName, workspace, cancellationToken);
        }
        catch (ConfigException e)
        {
            await Console.Error.WriteLineAsync($"vise: {e.Message}");
            return 2;
        }
    }

    private static async Task<int> RunCheckedAsync(string zone, FileInfo brief, string providerName, DirectoryInfo workspace, CancellationToken cancellationToken)
    {
        if (!brief.Exists)
        {
            throw new ConfigException($"no brief file {brief.FullName}");
        }

        var userPaths = UserPaths.FromEnvironment();
        var settings = ProviderCatalog.Load(userPaths.ProvidersFile).Get(providerName);
        var key = new ApiKeyResolver(userPaths, Environment.GetEnvironmentVariable).Resolve(settings);
        var project = new ProjectPaths(workspace.FullName);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var sessionDir = project.SessionDir(zone);
        var time = TimeProvider.System;

        using var events = new JsonlEventSink(Path.Combine(sessionDir, $"{stamp}.jsonl"));
        using var http = new HttpClient { Timeout = ModelTimeout };
        var model = new ModelClientFactory(http, new RetryPolicy(), text =>
        {
            events.Write(new RunWarning(time.GetUtcNow(), text));
            Console.Error.WriteLine(text);
        }).Create(settings, key);

        var sandbox = new WorkspaceSandbox(project.Root, WorkspaceSandbox.DefaultHidden);
        ITool[] readTools = [new ReadTool(sandbox), new GrepTool(sandbox), new FilesTool(sandbox)];
        var tools = new ToolRegistry(readTools, ToolAccess.Read);

        events.Write(new SessionStarted(time.GetUtcNow(), RunEvent.SchemaVersion, zone, "research", settings.Name, settings.Model));
        var started = time.GetTimestamp();
        AgentResult result;
        try
        {
            result = await new AgentLoop(model, tools, events, time)
                .RunAsync(PromptLibrary.Research, await File.ReadAllTextAsync(brief.FullName, cancellationToken), cancellationToken);
        }
        catch (Abstractions.Models.ProviderException e)
        {
            result = new AgentResult(AgentStatus.Failed, e.Message, 0, new(0, 0, 0, 0, 0), 0);
        }

        var status = result.Status == AgentStatus.Ok ? "ok" : "fail";
        events.Write(new RunnerEnd(time.GetUtcNow(), status, (long)time.GetElapsedTime(started).TotalMilliseconds, result.CostUsd));
        var report = Path.Combine(sessionDir, $"{stamp}.md");
        await File.WriteAllTextAsync(report, result.Text, cancellationToken);

        var u = result.Usage;
        Console.WriteLine($"VISE STATUS: {status}");
        Console.WriteLine($"STEPS: {result.Steps}");
        Console.WriteLine($"TOKENS in/cache/out: {u.Input}/{u.CacheRead}/{u.Output}");
        Console.WriteLine($"COST: {result.CostUsd:0.0000} USD");
        Console.WriteLine($"REPORT: {report}");
        return result.Status == AgentStatus.Ok ? 0 : 1;
    }
}
