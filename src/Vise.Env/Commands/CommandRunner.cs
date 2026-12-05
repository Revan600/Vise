using System.Text;
using Vise.Abstractions.Env;

namespace Vise.Env.Commands;

/// <summary>Runs a command line in a shell, logging all output; stops it at its time limit or when it goes silent too long.</summary>
public sealed class CommandRunner(TimeProvider time)
{
    public const int TailChars = 8_000;
    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);

    public async Task<CommandResult> RunAsync(CommandSpec spec, ICommandShell shell, string logPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var started = time.GetTimestamp();
        var lastOutput = started;
        var tail = new StringBuilder();
        var gate = new Lock();
        await using var log = new StreamWriter(logPath, append: false, new UTF8Encoding(false));

        void OnLine(string line)
        {
            lock (gate)
            {
                lastOutput = time.GetTimestamp();
                log.WriteLine(line);
                tail.Append(line).Append('\n');
                if (tail.Length > 2 * TailChars)
                {
                    tail.Remove(0, tail.Length - TailChars);
                }
            }
        }

        using var command = shell.Start(spec.Command, OnLine);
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

            long silentSince;
            lock (gate)
            {
                silentSince = lastOutput;
            }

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

        await command.WaitForExitAsync(CancellationToken.None);
        string text;
        lock (gate)
        {
            log.Flush();
            text = tail.Length <= TailChars ? tail.ToString() : tail.ToString(tail.Length - TailChars, TailChars);
        }

        var exitCode = end == CommandEnd.Exited ? command.ExitCode : -1;
        return new CommandResult(spec.Command, exitCode, end, text, logPath, time.GetElapsedTime(started));
    }

    public static string Tail(string text) => text.Length <= TailChars ? text : text[^TailChars..];
}
