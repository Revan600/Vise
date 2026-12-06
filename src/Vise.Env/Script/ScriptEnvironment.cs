using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vise.Abstractions.Env;
using Vise.Contracts.Extensions;
using Vise.Env.Commands;

namespace Vise.Env.Script;

/// <summary>
/// A build area the project's own script manages - a container, WSL, a CI runner, a remote farm. Vise hands it the
/// work and the commands as JSON on standard input and reads the results as JSON from standard output.
/// </summary>
/// <param name="commandLine">
/// How to start the script, run from the project root, with any of <see cref="Placeholders"/>; for example
/// <c>pwsh -File .vise/envs/docker.ps1 -Session {session} -Changes "{changes}"</c>.
/// </param>
public sealed partial class ScriptEnvironment(string name, string commandLine, string projectRoot, string session, string workDirectory) : IEnvironment
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    /// <summary>What the script's command line may name: the session, this environment, the project root, this run's folder, its changes and results folders.</summary>
    public static readonly IReadOnlyList<string> Placeholders = ["{session}", "{environment}", "{project}", "{run}", "{changes}", "{results}"];

    /// <summary>Lowercase <c>{word}</c> names in the command line that are not placeholders; shell <c>${var}</c> is left alone.</summary>
    public static IReadOnlyList<string> UnknownPlaceholders(string commandLine) =>
        [.. PlaceholderPattern().Matches(commandLine).Select(m => m.Value).Where(p => !Placeholders.Contains(p)).Distinct()];

    public string Name => name;

    // Files the commands write in the area are not reported: the area is not this machine's to compare.
    public async Task<EnvironmentRun> RunAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken) =>
        EnvironmentRun.Of(await RunCommandsAsync(changes, commands, resultsDirectory, cancellationToken));

    private async Task<IReadOnlyList<CommandResult>> RunCommandsAsync(
        IReadOnlyDictionary<string, byte[]?> changes, IReadOnlyList<CommandSpec> commands, string resultsDirectory, CancellationToken cancellationToken)
    {
        var run = Path.Combine(workDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        var changesDirectory = Path.Combine(run, "changes");
        foreach (var (path, content) in changes.Where(c => c.Value is not null))
        {
            var full = Path.Combine(changesDirectory, Areas.AreaPath.Checked(path).Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, content!, cancellationToken);
        }

        Directory.CreateDirectory(changesDirectory);
        var request = new ScriptRunRequest(
            ScriptRunRequest.Version,
            session,
            name,
            changesDirectory,
            [.. changes.Where(c => c.Value is null).Select(c => c.Key)],
            [.. commands.Select(c => new ScriptCommand(c.Command, (int)c.Timeout.TotalSeconds, (int)c.SilenceLimit.TotalSeconds))],
            resultsDirectory);
        var limit = commands.Aggregate(Margin, (total, c) => total + c.Timeout);
        var started = Stopwatch.StartNew();
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{session}"] = session,
            ["{environment}"] = name,
            ["{project}"] = projectRoot,
            ["{run}"] = run,
            ["{changes}"] = changesDirectory,
            [CommandPlaceholders.Results] = resultsDirectory,
        };
        if (values.FirstOrDefault(v => ShellCharacter().IsMatch(v.Value)) is { Key: not null } unsafeValue)
        {
            return [new CommandResult(commandLine, -1, CommandEnd.Exited,
                $"{unsafeValue.Key} would put '{unsafeValue.Value}' into the command line, and it holds a character the shell reads: move or rename the folder",
                Path.Combine(run, "script.log"), started.Elapsed)];
        }

        // One pass: a value that holds another placeholder's name is not replaced again.
        var line = PlaceholderPattern().Replace(commandLine, m => values.TryGetValue(m.Value, out var value) ? value : m.Value);
        var (exit, output, error) = await InvokeAsync(line, JsonSerializer.Serialize(request, ScriptProtocolJsonContext.Default.ScriptRunRequest), limit, cancellationToken);
        var response = Parse(output);
        if (exit != 0 || response is null)
        {
            var log = Path.Combine(run, "script.log");
            await File.WriteAllTextAsync(log, output + "\n" + error, cancellationToken);
            return [new CommandResult(commandLine, exit == 0 ? -1 : exit, CommandEnd.Exited,
                $"the environment script failed: {CommandRunner.Tail(error.Length > 0 ? error : output)}", log, started.Elapsed)];
        }

        var results = new List<CommandResult>();
        foreach (var command in response.Commands)
        {
            var log = Path.Combine(run, $"{results.Count}.log");
            await File.WriteAllTextAsync(log, command.Output, cancellationToken);
            var end = command.End switch { "timedOut" => CommandEnd.TimedOut, "stalled" => CommandEnd.Stalled, _ => CommandEnd.Exited };
            results.Add(new CommandResult(command.Command, command.ExitCode, end, CommandRunner.Tail(command.Output), log, started.Elapsed));
        }

        return results;
    }

    private async Task<(int Exit, string Output, string Error)> InvokeAsync(string line, string request, TimeSpan limit, CancellationToken cancellationToken)
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { Arguments = $"/d /s /c \"{line}\"" }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", line } };
        start.WorkingDirectory = projectRoot;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {line}");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.StandardInput.WriteAsync(request.AsMemory(), cancellationToken);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The script stopped reading (it exited early): its exit code and output say why.
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }

        return (process.ExitCode, await output, await error);
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // It has exited already, or a part of its tree could not be stopped: nothing more to do here.
        }
    }

    // The response is the last line of standard output that holds a JSON object, so a script may log before it.
    private static ScriptRunResponse? Parse(string output)
    {
        foreach (var line in output.Split('\n').Select(l => l.Trim()).Reverse())
        {
            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                return JsonSerializer.Deserialize(line, ScriptProtocolJsonContext.Default.ScriptRunResponse);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    [GeneratedRegex(@"(?<!\$)\{[a-z]+\}")]
    private static partial Regex PlaceholderPattern();

    // Characters cmd or sh would read in a value put into the command line as it is.
    [GeneratedRegex("[\"'`$;&|<>%^\\r\\n]")]
    private static partial Regex ShellCharacter();
}
