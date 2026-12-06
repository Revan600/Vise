using Vise.Abstractions.Env;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Workspace;

namespace Vise.Env.Ssh;

/// <summary>
/// A build area on another machine, reached over SSH: the work is uploaded, the commands run there, result files come
/// back. The journal of applied changes stays on this machine, so the run that follows a dead one puts the area back.
/// With <paramref name="baseFiles"/>, the area is first brought to the project's base: files whose hash differs from the
/// manifest of the last sync are uploaded, files the base no longer has are deleted.
/// </summary>
public sealed class SshEnvironment(
    string name, SshSettings settings, AppliedChanges journal, ObjectStore objects, CommandRunner runner, string logDirectory,
    Action<string> notify, TimeProvider time, Func<IReadOnlyList<LiveFile>>? baseFiles = null) : IEnvironment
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
                if (baseFiles is not null)
                {
                    SyncBase(connection, state, baseFiles());
                }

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

    private void SyncBase(SshConnection connection, string state, IReadOnlyList<LiveFile> files)
    {
        var manifestPath = SftpTree.Join(state, "manifest.bin");
        var synced = connection.Files.Exists(manifestPath) ? SyncManifest.Read(connection.Files.ReadAllBytes(manifestPath)) : [];
        var uploaded = 0;
        foreach (var file in files)
        {
            if (!synced.TryGetValue(file.Path, out var hash) || hash != file.Hash)
            {
                SftpTree.Upload(connection.Files, SftpTree.Join(connection.Area, file.Path), file.Read());
                uploaded++;
            }
        }

        var current = files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var deleted = 0;
        // The manifest lies on the remote machine: a path in it that leads out of the area is never deleted.
        foreach (var path in synced.Keys.Where(p => !current.Contains(p) && AreaPath.IsInside(p)))
        {
            var full = SftpTree.Join(connection.Area, path);
            if (connection.Files.Exists(full))
            {
                connection.Files.DeleteFile(full);
            }

            deleted++;
        }

        SftpTree.Upload(connection.Files, manifestPath, SyncManifest.Write(files));
        if (uploaded + deleted > 0)
        {
            notify($"brought {connection.Area} to the base: {uploaded} uploaded, {deleted} deleted");
        }
    }
}

/// <summary>What the remote area held after the last sync: path to content hash, binary.</summary>
internal static class SyncManifest
{
    private const int FormatVersion = 1;
    private static readonly byte[] Magic = "VSYN"u8.ToArray();

    public static Dictionary<string, string> Read(byte[] content)
    {
        var manifest = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new BinaryReader(new MemoryStream(content));
        try
        {
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || reader.ReadInt32() != FormatVersion)
            {
                return manifest;
            }

            for (var count = reader.ReadInt32(); count > 0; count--)
            {
                manifest[reader.ReadString()] = reader.ReadString();
            }
        }
        catch (EndOfStreamException)
        {
            manifest.Clear();
        }

        return manifest;
    }

    public static byte[] Write(IReadOnlyList<LiveFile> files)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(files.Count);
            foreach (var file in files)
            {
                writer.Write(file.Path);
                writer.Write(file.Hash);
            }
        }

        return stream.ToArray();
    }
}
