using Vise.Abstractions.Env;

namespace Vise.Env.Commands;

public static class CommandSequence
{
    /// <summary>Runs the commands in order until one fails, with <c>{results}</c> naming the results folder as the shell sees it.</summary>
    public static async Task<IReadOnlyList<CommandResult>> RunAsync(
        CommandRunner runner, ICommandShell shell, IReadOnlyList<CommandSpec> commands, string resultsDirectory, string logDirectory,
        CancellationToken cancellationToken)
    {
        var results = new List<CommandResult>();
        foreach (var command in commands)
        {
            var log = Path.Combine(logDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{results.Count}.log");
            var spec = command with { Command = command.Command.Replace(CommandPlaceholders.Results, resultsDirectory, StringComparison.Ordinal) };
            var result = await runner.RunAsync(spec, shell, log, cancellationToken);
            results.Add(result);
            if (!result.Succeeded)
            {
                break;
            }
        }

        return results;
    }

    /// <summary>One failed result for a run that could not start; the message says why.</summary>
    public static IReadOnlyList<CommandResult> Failed(string command, string message, string logPath, TimeSpan duration)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllText(logPath, message);
        return [new CommandResult(command, -1, CommandEnd.Exited, CommandRunner.Tail(message), logPath, duration)];
    }
}
