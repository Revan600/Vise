using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Contracts.Extensions;

namespace Vise.Tools.Project;

/// <summary>A project tool as its file declares it.</summary>
public sealed record ProjectToolSpec(string Name, string Description, JsonObject InputSchema, IReadOnlyList<string> Command, TimeSpan Timeout, IReadOnlyList<string> Modes);

/// <summary>The project's own tools, <c>.vise/tools/&lt;name&gt;.json</c> (<see cref="ProjectToolProtocol"/>).</summary>
public static partial class ProjectTools
{
    private static readonly string[] AllModes = ["implement", "research", "review"];

    /// <summary>The tools of a mode; a file that cannot be used is skipped with a warning that says why.</summary>
    /// <param name="taken">Names of the built-in tools: a project tool may not take one.</param>
    public static IReadOnlyList<ITool> Load(
        string viseDir, string projectRoot, string mode, IReadOnlyDictionary<string, string> trees, IReadOnlySet<string> taken, Action<string> warn)
    {
        var dir = Path.Combine(viseDir, "tools");
        if (!Directory.Exists(dir))
        {
            return [];
        }

        var tools = new List<ITool>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                var spec = Parse(file, dir, projectRoot);
                if (taken.Contains(spec.Name))
                {
                    warn($"project tool {spec.Name} ({file}) has the name of a built-in tool; it is left out");
                }
                else if (spec.Modes.Contains(mode))
                {
                    tools.Add(new ProjectTool(spec, projectRoot, mode, trees));
                }
            }
            catch (Exception e) when (e is JsonException or InvalidDataException)
            {
                warn($"project tool {file} is left out: {e.Message}");
            }
        }

        return tools;
    }

    public static ProjectToolSpec Parse(string file, string dir, string projectRoot)
    {
        var json = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new InvalidDataException("not a JSON object");
        var name = Path.GetFileNameWithoutExtension(file);
        if (!ToolName().IsMatch(name))
        {
            throw new InvalidDataException("the file name is the tool's name: lower case letters, digits and _");
        }

        if (json["readOnly"]?.GetValue<bool>() == false)
        {
            throw new InvalidDataException("a project tool reads; tools that change files are not supported");
        }

        var command = (json["command"] as JsonArray ?? throw new InvalidDataException("no command"))
            .Select(a => a?.ToString().Replace("{dir}", dir, StringComparison.Ordinal).Replace("{project}", projectRoot, StringComparison.Ordinal)
                ?? throw new InvalidDataException("an empty part of the command"))
            .ToList();
        if (command.Count == 0)
        {
            throw new InvalidDataException("an empty command");
        }

        var modes = (json["modes"] as JsonArray)?.Select(m => m?.ToString() ?? "").ToList() ?? [.. AllModes];
        if (modes.FirstOrDefault(m => !AllModes.Contains(m)) is { } unknown)
        {
            throw new InvalidDataException($"unknown mode '{unknown}'; modes are {string.Join(", ", AllModes)}");
        }

        return new ProjectToolSpec(
            name,
            json["description"]?.ToString() ?? throw new InvalidDataException("no description"),
            json["inputSchema"]?.DeepClone() as JsonObject ?? new JsonObject { ["type"] = "object" },
            command,
            TimeSpan.FromSeconds(json["timeoutSeconds"]?.GetValue<int>() ?? 120),
            modes);
    }

    [GeneratedRegex(@"\A[a-z][a-z0-9_]{0,63}\z")]
    private static partial Regex ToolName();
}

/// <summary>A project tool: the program gets the input on standard input and answers on standard output.</summary>
internal sealed class ProjectTool(ProjectToolSpec spec, string projectRoot, string mode, IReadOnlyDictionary<string, string> trees) : ITool
{
    private const int ErrorTailChars = 2_000;

    public ToolSchema Schema { get; } = new(spec.Name, spec.Description, spec.InputSchema);

    public ToolAccess Access => ToolAccess.Read;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(spec.Command[0])
        {
            WorkingDirectory = projectRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in spec.Command.Skip(1))
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment[ProjectToolProtocol.Workspace] = projectRoot;
        start.Environment[ProjectToolProtocol.Tool] = spec.Name;
        start.Environment[ProjectToolProtocol.Mode] = mode;
        start.Environment[ProjectToolProtocol.Trees] = string.Join(';', trees.Select(t => $"{t.Key}={t.Value}"));
        start.Environment[ProjectToolProtocol.Protocol] = ProjectToolProtocol.Version.ToString(CultureInfo.InvariantCulture);

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("no process");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ToolOutcome.Error($"{spec.Name}: cannot start {spec.Command[0]}: {e.Message}");
        }

        using (process)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(spec.Timeout);
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                try
                {
                    await process.StandardInput.WriteAsync(input.ToJsonString().AsMemory(), limit.Token);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // A child that exits before reading stdin breaks the pipe; its exit code and stderr tell why.
                }

                await process.WaitForExitAsync(limit.Token);
                var answer = await output;
                var errors = await error;
                if (process.ExitCode != 0)
                {
                    return ToolOutcome.Error($"{spec.Name} exited {process.ExitCode}: {Tail(errors.Length > 0 ? errors : answer)}");
                }

                return ToolOutcome.Ok(answer.Length <= ProjectToolProtocol.MaxAnswerChars
                    ? answer
                    : answer[..ProjectToolProtocol.MaxAnswerChars] + $"\n[cut at {ProjectToolProtocol.MaxAnswerChars} of {answer.Length} chars]");
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                process.Kill(entireProcessTree: true);
                cancellationToken.ThrowIfCancellationRequested();
                return ToolOutcome.Error(e is IOException
                    ? $"{spec.Name}: {e.Message}"
                    : $"{spec.Name} took longer than its limit of {spec.Timeout.TotalSeconds:0} s and was stopped");
            }
        }
    }

    private static string Tail(string text) => text.Length <= ErrorTailChars ? text.Trim() : "..." + text[^ErrorTailChars..].Trim();
}
