using Vise.Abstractions.Vcs;
using Vise.Config;
using Vise.Prompts;

namespace Vise.Cli.Running;

internal static class CommandErrors
{
    public const int ConfigError = 2;

    /// <summary>Runs a command body; configuration, VCS, include and data file errors become one line and exit code 2.</summary>
    public static async Task<int> GuardAsync(Func<Task<int>> body)
    {
        try
        {
            return await body();
        }
        catch (Exception e) when (e is ConfigException or VcsException or MarkdownIncludeException or InvalidDataException)
        {
            await Console.Error.WriteLineAsync($"vise: {e.Message}");
            return ConfigError;
        }
    }
}
