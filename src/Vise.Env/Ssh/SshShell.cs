using System.Text;
using Renci.SshNet;
using Vise.Env.Commands;

namespace Vise.Env.Ssh;

/// <summary>
/// Runs commands in a folder of a POSIX machine. sshd starts every command as a session leader, so the command's
/// process id, kept in a file of its own next to <paramref name="pidFile"/>, names the process group that stopping it
/// kills; the file goes when the command ends, so no kill reads the id of a command before.
/// </summary>
public sealed class SshShell(SshClient client, string workingDirectory, string pidFile) : ICommandShell
{
    private static readonly TimeSpan ChannelGrace = TimeSpan.FromSeconds(10);

    public IStartedCommand Start(string command, Action<string> onLine)
    {
        var pid = $"{pidFile}.{Guid.NewGuid():N}";
        var ssh = client.CreateCommand($"cd {Quote(workingDirectory)} && echo $$ > {Quote(pid)} && exec sh -c {Quote(command)}");
        var execution = ssh.ExecuteAsync();
        var started = new Started(client, ssh, pid);
        started.Track(Task.WhenAll(execution, PumpAsync(ssh.OutputStream, onLine), PumpAsync(ssh.ExtendedOutputStream, onLine)));
        return started;
    }

    public static string Quote(string text) => $"'{text.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    private static Task PumpAsync(Stream stream, Action<string> onLine) => Task.Run(async () =>
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        while (await reader.ReadLineAsync() is { } line)
        {
            onLine(line);
        }
    });

    private sealed class Started(SshClient client, SshCommand ssh, string pidFile) : IStartedCommand
    {
        private Task exited = Task.CompletedTask;
        private volatile bool killed;

        public bool HasExited => exited.IsCompleted;

        public int ExitCode => ssh.ExitStatus ?? -1;

        public void Track(Task running) => exited = Settle(running);

        public Task WaitForExitAsync(CancellationToken cancellationToken) => exited.WaitAsync(cancellationToken);

        public void Kill()
        {
            killed = true;
            var pid = Quote(pidFile);
            // With the connection gone the remote command dies with its session: only the channel is left to close.
            Quietly(() => client.RunCommand($"p=$(cat {pid} 2>/dev/null) && {{ kill -KILL -\"$p\" 2>/dev/null || kill -KILL \"$p\"; }}; true").Dispose());

            // A child that left the group can keep the channel open; closing it ends the wait.
            _ = Task.Delay(ChannelGrace).ContinueWith(_ =>
            {
                if (!exited.IsCompleted)
                {
                    ssh.Dispose();
                }
            }, TaskScheduler.Default);
        }

        public void Dispose() => ssh.Dispose();

        private async Task Settle(Task running)
        {
            try
            {
                await running;
            }
            catch (Exception) when (killed)
            {
            }
            finally
            {
                Quietly(() => client.RunCommand($"rm -f {Quote(pidFile)}").Dispose());
            }
        }

        private static void Quietly(Action remote)
        {
            try
            {
                remote();
            }
            catch (Exception e) when (e is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException or ObjectDisposedException
                                          or InvalidOperationException)
            {
            }
        }
    }
}
