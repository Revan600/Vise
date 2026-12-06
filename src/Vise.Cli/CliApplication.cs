using System.CommandLine;
using Vise.Cli.Commands;

namespace Vise.Cli;

/// <summary>Composition root of the command line: every command is registered here and nowhere else.</summary>
public static class CliApplication
{
    public static RootCommand Create()
    {
        var root = new RootCommand("Vise: a harness for coding agents that work through tools, not a shell.");
        root.Subcommands.Add(InitCommand.Create());
        root.Subcommands.Add(ResearchCommand.Create());
        root.Subcommands.Add(RunCommand.Create());
        root.Subcommands.Add(ContinueCommand.Create());
        root.Subcommands.Add(ReviewCommand.Create());
        root.Subcommands.Add(PublishCommand.Create());
        root.Subcommands.Add(StopCommand.Create());
        root.Subcommands.Add(WatchCommand.Create());
        root.Subcommands.Add(BenchCommand.Create());
        return root;
    }
}
