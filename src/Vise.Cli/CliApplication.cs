using System.CommandLine;

namespace Vise.Cli;

/// <summary>Composition root of the command line: every command is registered here and nowhere else.</summary>
public static class CliApplication
{
    public static RootCommand Create()
    {
        var root = new RootCommand("Vise: a harness for coding agents that work through tools, not a shell.");
        return root;
    }
}
