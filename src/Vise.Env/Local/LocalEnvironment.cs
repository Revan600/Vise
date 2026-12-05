using Vise.Abstractions.Env;

namespace Vise.Env.Local;

/// <summary>A build area on this machine; result files are written straight into the local results folder.</summary>
public sealed class LocalEnvironment(string name, BuildArea area, CommandRunner runner, string logDirectory, Action<string> notify) : IEnvironment
{
    public string Name => name;

    public async Task<IReadOnlyList<CommandResult>> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
    {
        var results = new List<CommandResult>();
        using var held = await area.AcquireAsync(notify, cancellationToken);
        try
        {
            area.Apply(changes);
            foreach (var command in commands)
            {
                var log = Path.Combine(logDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{results.Count}.log");
                var spec = command with { Command = command.Command.Replace(CommandPlaceholders.Results, resultsDirectory, StringComparison.Ordinal) };
                var result = await runner.RunAsync(spec, area.Root, log, cancellationToken);
                results.Add(result);
                if (!result.Succeeded)
                {
                    break;
                }
            }
        }
        finally
        {
            area.Revert();
        }

        return results;
    }
}
