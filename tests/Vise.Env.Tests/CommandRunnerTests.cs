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

    [Fact]
    public async Task Output_that_comes_after_a_stop_is_dropped_not_written_to_a_closed_log()
    {
        var shell = new ScriptedShell { Exits = false };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var running = new CommandRunner(TimeProvider.System).RunAsync(
            new CommandSpec("x", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)), shell, Path.Combine(dir, "stop.log"), stop.Token);
        shell.OnLine!("before");

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        shell.OnLine!("after");

        Assert.True(shell.Killed);
        Assert.Equal("before\n", File.ReadAllText(Path.Combine(dir, "stop.log")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_command_whose_output_stays_open_after_it_exits_is_not_waited_for_forever()
    {
        var shell = new ScriptedShell { Exits = true, Drains = false };

        var result = await new CommandRunner(TimeProvider.System, TimeSpan.FromMilliseconds(200)).RunAsync(
            new CommandSpec("x", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)), shell, Path.Combine(dir, "open.log"), Token);

        Assert.Equal(CommandEnd.Exited, result.End);
        Assert.Contains("the output was still open", result.Tail);
    }

    /// <summary>A command that runs until killed or exits at once, with output that drains or never ends.</summary>
    private sealed class ScriptedShell : ICommandShell, IStartedCommand
    {
        private readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Exits { get; init; }

        public bool Drains { get; init; } = true;

        public bool Killed { get; private set; }

        public Action<string>? OnLine { get; private set; }

        public bool HasExited => Exits || Killed;

        public int ExitCode => 0;

        public IStartedCommand Start(string command, Action<string> onLine)
        {
            OnLine = onLine;
            if (Exits && Drains)
            {
                done.TrySetResult();
            }

            return this;
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken) => done.Task.WaitAsync(cancellationToken);

        public void Kill() => Killed = true;

        public void Dispose()
        {
        }
    }
}
