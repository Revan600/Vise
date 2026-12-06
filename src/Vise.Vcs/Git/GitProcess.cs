using System.Diagnostics;
using System.Text;
using Vise.Abstractions.Vcs;

namespace Vise.Vcs.Git;

/// <summary>Runs the user's <c>git</c> in a repository.</summary>
internal sealed class GitProcess(string repository)
{
    public async Task<string> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken, byte[]? input = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var output = new MemoryStream();
        await RunAsync(args, output, cancellationToken, input, environment);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    public Task RunAsync(IReadOnlyList<string> args, Stream output, CancellationToken cancellationToken, byte[]? input = null, IReadOnlyDictionary<string, string>? environment = null) =>
        RunAcceptingAsync(args, output, [0], cancellationToken, input, environment);

    /// <summary>Runs git and returns its exit code, which must be one of <paramref name="accepted"/>.</summary>
    public async Task<int> RunAcceptingAsync(
        IReadOnlyList<string> args, Stream output, IReadOnlyCollection<int> accepted, CancellationToken cancellationToken, byte[]? input = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = repository,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new VcsException("git could not be started");
        using var stop = cancellationToken.Register(() => Kill(process));
        // Both outputs are read while the input is written: git may answer before it has read all of it, and a full pipe
        // on either side would leave both processes waiting for each other.
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var copied = process.StandardOutput.BaseStream.CopyToAsync(output, CancellationToken.None);
        try
        {
            if (input is not null)
            {
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(input, cancellationToken);
                }
                catch (IOException)
                {
                    // git stopped reading; its exit code and message say why.
                }
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(CancellationToken.None);
        }
        finally
        {
            // The readers finish before the process and the caller's stream go away, whatever ended the wait.
            Kill(process);
            await Task.WhenAll(copied, error).ContinueWith(static _ => { }, TaskScheduler.Default);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await copied;
        return accepted.Contains(process.ExitCode)
            ? process.ExitCode
            : throw new VcsException($"git {string.Join(' ', args)} failed: {(await error).Trim()}");
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or NotSupportedException)
        {
            // It has exited already, or part of its tree could not be stopped: the caller's cancellation must not fail for it.
        }
    }
}
