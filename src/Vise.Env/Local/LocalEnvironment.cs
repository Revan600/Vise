using Vise.Abstractions.Env;
using Vise.Env.Areas;
using Vise.Env.Commands;

namespace Vise.Env.Local;

/// <summary>A build area on this machine; result files are written straight into the local results folder.</summary>
public sealed class LocalEnvironment(string name, BuildArea area, CommandRunner runner, string logDirectory, Action<string> notify) : IEnvironment
{
    public string Name => name;

    public async Task<IReadOnlyList<CommandResult>> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
    {
        using var held = await area.AcquireAsync(notify, cancellationToken);
        try
        {
            area.Apply(changes);
            return await CommandSequence.RunAsync(runner, new LocalShell(area.Root), commands, resultsDirectory, logDirectory, cancellationToken);
        }
        finally
        {
            area.Revert();
        }
    }
}
