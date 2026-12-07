using System.Diagnostics;
using System.Text;
using Vise.Env.Commands;

namespace Vise.Env.Local;

/// <summary>cmd on Windows, /bin/sh elsewhere, in a folder of this machine.</summary>
public sealed class LocalShell(string workingDirectory) : ICommandShell
{
    public IStartedCommand Start(string command, Action<string> onLine)
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"{command}\"" }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
        start.WorkingDirectory = workingDirectory;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;

        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => Deliver(e.Data, onLine);
        process.ErrorDataReceived += (_, e) => Deliver(e.Data, onLine);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new Started(process);
    }

    private static void Deliver(string? line, Action<string> onLine)
    {
        if (line is not null)
        {
            onLine(line);
        }
    }

    private sealed class Started(Process process) : IStartedCommand
    {
        public bool HasExited => process.HasExited;

        public int ExitCode => process.ExitCode;

        public Task WaitForExitAsync(CancellationToken cancellationToken) => process.WaitForExitAsync(cancellationToken);

        public void Kill()
        {
            try
            {
                process.Kill(entireProcessTree: true);
                // On Windows Kill signals termination asynchronously; wait briefly so open handles to the area close.
                process.WaitForExit(5_000);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Dispose() => process.Dispose();
    }
}
