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

    public async Task RunAsync(IReadOnlyList<string> args, Stream output, CancellationToken cancellationToken, byte[]? input = null, IReadOnlyDictionary<string, string>? environment = null)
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
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        if (input is not null)
        {
            await process.StandardInput.BaseStream.WriteAsync(input, cancellationToken);
        }

        process.StandardInput.Close();
        await process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
        {
            throw new VcsException($"git {string.Join(' ', args)} failed: {(await error).Trim()}");
        }
    }
}
