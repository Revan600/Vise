namespace Vise.Abstractions.Env;

/// <param name="Command">A shell command line, run from the build area's root.</param>
public sealed record CommandSpec(string Command, TimeSpan Timeout, TimeSpan SilenceLimit);

public enum CommandEnd
{
    Exited,
    TimedOut,
    Stalled,
}

/// <param name="Tail">The end of the command's output, for messages; the whole output is in <paramref name="LogPath"/>.</param>
public sealed record CommandResult(string Command, int ExitCode, CommandEnd End, string Tail, string LogPath, TimeSpan Duration)
{
    public bool Succeeded => End == CommandEnd.Exited && ExitCode == 0;
}

/// <param name="Written">
/// Source files the commands themselves wrote (code generators, formatters), outside the applied changes and hidden
/// folders: path to content, or null for a file they deleted. Empty where the environment cannot tell.
/// </param>
public sealed record EnvironmentRun(IReadOnlyList<CommandResult> Commands, IReadOnlyDictionary<string, byte[]?> Written)
{
    public static EnvironmentRun Of(IReadOnlyList<CommandResult> commands) => new(commands, new Dictionary<string, byte[]?>());
}

/// <summary>Where the work is built and tested: a build area the agent's changes are applied to for a while.</summary>
public interface IEnvironment
{
    string Name { get; }

    /// <summary>
    /// Takes the build area (waiting for other runs to finish), applies the changes, runs the commands in order until one
    /// fails, and puts the area back as it was.
    /// </summary>
    /// <param name="changes">Path to content, or null to delete; empty to run on the base.</param>
    /// <param name="resultsDirectory">
    /// A local folder: <c>{results}</c> in a command stands for the environment's own folder for result files, whose
    /// content ends up here when the commands are done.
    /// </param>
    Task<EnvironmentRun> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken);
}

public static class CommandPlaceholders
{
    public const string Results = "{results}";
}
