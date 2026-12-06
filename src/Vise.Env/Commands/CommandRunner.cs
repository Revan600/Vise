using System.Text;
using Vise.Abstractions.Env;

namespace Vise.Env.Commands;

/// <summary>Runs a command line in a shell, logging all output; stops it at its time limit or when it goes silent too long.</summary>
/// <param name="drainLimit">How long output may still come after the command exited or was killed; default <see cref="DrainLimit"/>.</param>
public sealed class CommandRunner(TimeProvider time, TimeSpan? drainLimit = null)
{
    public const int TailChars = 8_000;
    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);

    /// <summary>How long a command's output may still come after it exited or was killed (a child that keeps the pipe).</summary>
    public static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(30);

    public async Task<CommandResult> RunAsync(CommandSpec spec, ICommandShell shell, string logPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var started = time.GetTimestamp();
        var lastOutput = started;
        var tail = new StringBuilder();
        var gate = new Lock();
        var closed = false;
        await using var log = new StreamWriter(logPath, append: false, new UTF8Encoding(false));

        // Output can still arrive while the log closes (a killed command's readers): it is dropped, not written to a closed log.
        void OnLine(string line)
        {
            lock (gate)
            {
                if (closed)
                {
                    return;
                }

                lastOutput = time.GetTimestamp();
                log.WriteLine(line);
                tail.Append(line).Append('\n');
                if (tail.Length > 2 * TailChars)
                {
                    tail.Remove(0, tail.Length - TailChars);
                }
            }
        }

        try
        {
            return await WatchAsync(spec, shell, logPath, started, OnLine, () =>
            {
                lock (gate)
                {
                    return lastOutput;
                }
            }, () =>
            {
                lock (gate)
                {
                    log.Flush();
                    return tail.Length <= TailChars ? tail.ToString() : tail.ToString(tail.Length - TailChars, TailChars);
                }
            }, cancellationToken);
        }
        finally
        {
            lock (gate)
            {
                closed = true;
            }
        }
    }

    private async Task<CommandResult> WatchAsync(
        CommandSpec spec, ICommandShell shell, string logPath, long started, Action<string> onLine, Func<long> lastOutput, Func<string> tailText,
        CancellationToken cancellationToken)
    {
        using var command = shell.Start(spec.Command, onLine);
        var end = CommandEnd.Exited;
        while (!command.HasExited)
        {
            try
            {
                await command.WaitForExitAsync(cancellationToken).WaitAsync(WatchInterval, cancellationToken);
            }
            catch (TimeoutException)
            {
            }
            catch (OperationCanceledException)
            {
                command.Kill();
                throw;
            }

            var silentSince = lastOutput();
            if (!command.HasExited && time.GetElapsedTime(started) > spec.Timeout)
            {
                end = CommandEnd.TimedOut;
            }
            else if (!command.HasExited && time.GetElapsedTime(silentSince) > spec.SilenceLimit)
            {
                end = CommandEnd.Stalled;
            }

            if (end != CommandEnd.Exited)
            {
                command.Kill();
                break;
            }
        }

        try
        {
            await command.WaitForExitAsync(CancellationToken.None).WaitAsync(drainLimit ?? DrainLimit, CancellationToken.None);
        }
        catch (TimeoutException)
        {
            // A process the command left behind holds its output open: the result stands without the rest of it.
            onLine($"[vise: the output was still open {(drainLimit ?? DrainLimit).TotalSeconds:0} s after the command ended; not waited for]");
        }

        var text = tailText();
        var exitCode = end == CommandEnd.Exited ? command.ExitCode : -1;
        return new CommandResult(spec.Command, exitCode, end, text, logPath, time.GetElapsedTime(started));
    }

    public static string Tail(string text) => text.Length <= TailChars ? text : text[^TailChars..];
}
