using Vise.Abstractions.Env;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Workspace;

namespace Vise.Env.Ssh;

/// <summary>
/// A build area on another machine, reached over SSH: the work is uploaded, the commands run there, result files come
/// back. The journal of applied changes stays on this machine, so the run that follows a dead one puts the area back.
/// </summary>
public sealed class SshEnvironment(
    string name, SshSettings settings, AppliedChanges journal, ObjectStore objects, CommandRunner runner, string logDirectory,
    Action<string> notify, TimeProvider time) : IEnvironment
{
    // Inside the area, where a project's own .vise folder is ignored by its version control.
    private const string StateFolder = ".vise/cache/ssh";

    public string Name => name;

    // Files the commands write in the area are not reported: the area is not this machine's to compare.
    public async Task<EnvironmentRun> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken) =>
        EnvironmentRun.Of(await RunCommandsAsync(changes, commands, resultsDirectory, cancellationToken));

    private async Task<IReadOnlyList<CommandResult>> RunCommandsAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        SshConnection connection;
        try
        {
            connection = SshConnection.Open(settings);
        }
        catch (Exception e) when (SshConnection.IsConnectionFailure(e))
        {
            return Failed($"cannot reach the environment: {e.Message}", started);
        }

        using (connection)
        {
            var state = SftpTree.Join(connection.Area, StateFolder);
            var area = new BuildArea(new SftpAreaFiles(connection.Files, connection.Area), new SftpLock(connection.Files, SftpTree.Join(state, "lock"), time), journal, objects);
            using var held = await area.AcquireAsync(notify, cancellationToken);
            var remoteResults = SftpTree.Join(state, "results");
            try
            {
                area.Apply(changes);
                SftpTree.DeleteTree(connection.Files, remoteResults);
                SftpTree.CreateDirectories(connection.Files, remoteResults);
                var shell = new SshShell(connection.Shell, connection.Area, SftpTree.Join(state, "run.pid"));
                var results = await CommandSequence.RunAsync(runner, shell, commands, remoteResults, logDirectory, cancellationToken);
                SftpTree.Download(connection.Files, remoteResults, resultsDirectory);
                return results;
            }
            catch (Exception e) when (SshConnection.IsConnectionFailure(e))
            {
                return Failed($"the connection to the environment broke: {e.Message}", started);
            }
            finally
            {
                try
                {
                    area.Revert();
                }
                catch (Exception e) when (SshConnection.IsConnectionFailure(e))
                {
                    notify($"could not put back build area {area.Root} ({e.Message}); the next run will");
                }
            }
        }
    }

    private IReadOnlyList<CommandResult> Failed(string message, long started) =>
        CommandSequence.Failed($"ssh {settings.User}@{settings.Host}", message,
            Path.Combine(logDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-ssh.log"), time.GetElapsedTime(started));
}
