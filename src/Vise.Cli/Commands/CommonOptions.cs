using System.CommandLine;
using Vise.Cli.Running;

namespace Vise.Cli.Commands;

/// <summary>Options several commands share, created fresh per command.</summary>
internal static class CommonOptions
{
    public static Option<string> Zone() => new("--zone") { Description = "Name of the session.", Required = true };

    public static Option<FileInfo> Brief() => new("--brief") { Description = "Markdown file with the task.", Required = true };

    public static Option<string> Provider() => new("--provider")
    {
        Description = $"Provider name from providers.json, or '{AgentRunner.AutoProvider}' for the pool (default '{AgentRunner.AutoProvider}').",
        DefaultValueFactory = _ => AgentRunner.AutoProvider,
    };

    public static Option<string?> ReviewProvider() => new("--review-provider") { Description = "The reviewer's provider; default review.provider of .vise/vise.json." };

    public static Option<string?> Environment() => new("--environment")
    {
        Description = "Which of the environments in .vise/vise.json builds and tests the work; default its 'environment'.",
    };

    public static Option<DirectoryInfo> Workspace() => new("--workspace") { Description = "Project root; default the current folder." };

    public static DirectoryInfo WorkspaceOrCurrent(this ParseResult result, Option<DirectoryInfo> option) =>
        result.GetValue(option) ?? new DirectoryInfo(System.Environment.CurrentDirectory);
}
