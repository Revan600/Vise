using Vise.Abstractions.Env;
using Vise.Env.Commands;
using Vise.Env.Local;

namespace Vise.Env.Tests;

public sealed class CommandRunnerTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("vise-runner-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Sleep(int seconds) => OperatingSystem.IsWindows() ? $"ping -n {seconds + 1} 127.0.0.1 >nul" : $"sleep {seconds}";

    private Task<CommandResult> Run(string command, double timeoutSeconds = 30, double silenceSeconds = 30) =>
        new CommandRunner(TimeProvider.System).RunAsync(
            new CommandSpec(command, TimeSpan.FromSeconds(timeoutSeconds), TimeSpan.FromSeconds(silenceSeconds)), new LocalShell(dir), Path.Combine(dir, "run.log"), Token);

    [Fact]
    public async Task The_exit_code_and_output_come_back()
    {
        var result = await Run("echo hello&& exit 3");

        Assert.Equal(CommandEnd.Exited, result.End);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("hello", result.Tail);
        Assert.Contains("hello", File.ReadAllText(result.LogPath));
    }

    [Fact]
    public async Task A_command_past_its_time_limit_is_stopped()
    {
        var result = await Run(Sleep(20), timeoutSeconds: 2);

        Assert.Equal(CommandEnd.TimedOut, result.End);
        Assert.True(result.Duration < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task A_silent_command_is_stopped_as_stalled()
    {
        var result = await Run(Sleep(20), silenceSeconds: 2);

        Assert.Equal(CommandEnd.Stalled, result.End);
        Assert.False(result.Succeeded);
    }
}
