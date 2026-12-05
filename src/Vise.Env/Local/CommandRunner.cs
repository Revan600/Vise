using System.Diagnostics;
using System.Text;
using Vise.Abstractions.Env;

namespace Vise.Env.Local;

/// <summary>Runs a shell command line, logging all output; stops it at its time limit or when it goes silent too long.</summary>
public sealed class CommandRunner(TimeProvider time)
{
    public const int TailChars = 8_000;
    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);

    public async Task<CommandResult> RunAsync(CommandSpec spec, string workingDirectory, string logPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var started = time.GetTimestamp();
        var lastOutput = started;
        var tail = new StringBuilder();
        var gate = new Lock();
        await using var log = new StreamWriter(logPath, append: false, new UTF8Encoding(false));

        void OnLine(string? line)
        {
            if (line is null)
            {
                return;
            }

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

        using var process = new Process { StartInfo = Shell(spec.Command, workingDirectory) };
        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var end = CommandEnd.Exited;
        while (!process.HasExited)
        {
            try
            {
                await process.WaitForExitAsync(cancellationToken).WaitAsync(WatchInterval, cancellationToken);
            }
            catch (TimeoutException)
            {
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }

            long silentSince;
            lock (gate)
            {
                silentSince = lastOutput;
            }

            if (!process.HasExited && time.GetElapsedTime(started) > spec.Timeout)
            {
                end = CommandEnd.TimedOut;
            }
            else if (!process.HasExited && time.GetElapsedTime(silentSince) > spec.SilenceLimit)
            {
                end = CommandEnd.Stalled;
            }

            if (end != CommandEnd.Exited)
            {
                process.Kill(entireProcessTree: true);
                break;
            }
        }

        await process.WaitForExitAsync(CancellationToken.None);
        string text;
        lock (gate)
        {
            log.Flush();
            text = tail.Length <= TailChars ? tail.ToString() : tail.ToString(tail.Length - TailChars, TailChars);
        }

        var exitCode = end == CommandEnd.Exited ? process.ExitCode : -1;
        return new CommandResult(spec.Command, exitCode, end, text, logPath, time.GetElapsedTime(started));
    }

    private static ProcessStartInfo Shell(string command, string workingDirectory)
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"{command}\"" }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
        start.WorkingDirectory = workingDirectory;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = false;
        start.UseShellExecute = false;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        return start;
    }
}
