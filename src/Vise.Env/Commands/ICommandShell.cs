namespace Vise.Env.Commands;

/// <summary>Starts command lines somewhere: this machine, a remote one.</summary>
public interface ICommandShell
{
    /// <summary>Starts the command; every line it prints, standard error included, goes to <paramref name="onLine"/>.</summary>
    IStartedCommand Start(string command, Action<string> onLine);
}

public interface IStartedCommand : IDisposable
{
    bool HasExited { get; }

    /// <summary>The exit code once it has exited; -1 when it ended without one.</summary>
    int ExitCode { get; }

    /// <summary>Completes once the command has exited and all its output was delivered.</summary>
    Task WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>Stops the command and everything it started.</summary>
    void Kill();
}
