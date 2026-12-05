using System.Text.Json.Serialization;

namespace Vise.Contracts.Extensions;

/// <summary>
/// What Vise sends a script environment on standard input: the work to apply, the commands to run, where to put result
/// files. The script takes its build area, applies the work, runs the commands in order until one fails, copies result
/// files over, and puts the area back.
/// </summary>
/// <param name="Session">The work session the run belongs to; parallel sessions may need separate build areas.</param>
/// <param name="Environment">The environment's name in <c>.vise/vise.json</c>.</param>
/// <param name="ChangesDirectory">A local folder holding every changed file at its workspace-relative path.</param>
/// <param name="Deleted">Workspace-relative paths the work deletes.</param>
/// <param name="ResultsDirectory">A local folder for the commands' result files; <c>{results}</c> in a command stands for the script's own folder.</param>
public sealed record ScriptRunRequest(
    int Protocol, string Session, string Environment, string ChangesDirectory, IReadOnlyList<string> Deleted, IReadOnlyList<ScriptCommand> Commands, string ResultsDirectory)
{
    public const int Version = 1;
}

public sealed record ScriptCommand(string Command, int TimeoutSeconds, int SilenceSeconds);

/// <summary>What the script prints on standard output when it is done: one entry per command it ran.</summary>
public sealed record ScriptRunResponse(int Protocol, IReadOnlyList<ScriptCommandResult> Commands);

/// <param name="End"><c>exited</c>, <c>timedOut</c> or <c>stalled</c>.</param>
public sealed record ScriptCommandResult(string Command, int ExitCode, string End, string Output);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ScriptRunRequest))]
[JsonSerializable(typeof(ScriptRunResponse))]
public sealed partial class ScriptProtocolJsonContext : JsonSerializerContext;
