using System.Diagnostics;

namespace Vise.Snapshots.Tests;

/// <summary>A throwaway git repository for checking our output against git itself.</summary>
internal sealed class GitRepo : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("vise-git-").FullName;

    public GitRepo()
    {
        Git("init", "-q");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "user.name", "test");
        Git("config", "core.autocrlf", "false");
    }

    public void Write(string path, string content) => File.WriteAllText(Path.Combine(Root, path), content);

    public string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    public void Commit()
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", "base");
    }

    public string Git(params string[] args) => Run(null, args);

    public string Run(string? input, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }

        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(Root, recursive: true);
    }
}
